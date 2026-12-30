using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DuckDB.NET.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;

namespace app.ApiService.Endpoints;

public static class ApiEndpoints
{
    private const int MaxResultRows = 1000;
    private const int MaxSchemaTables = 20;
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromMinutes(5);

    private static readonly Regex FencedSqlRegex = new(
        "```(?:sql)?\\s*(.*?)```",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex LeadingStatementRegex = new(
        "^\\s*(SELECT|WITH)\\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ForbiddenRegex = new(
        "\\b(INSERT|UPDATE|DELETE|DROP|ALTER|CREATE|COPY|ATTACH|DETACH|PRAGMA|INSTALL|LOAD|EXPORT|VACUUM|CHECKPOINT|CALL|EXECUTE|SET|RESET)\\b|read_csv|read_parquet|read_json|parquet_scan|read_text|read_blob|glob\\s*\\(",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LimitRegex = new(
        "\\bLIMIT\\s+(\\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static WebApplication MapApiEndpoints(this WebApplication app)
    {
        app.MapGet("/", () => "API service is running. Use /api/chat to chat with the local model, or /api/ask to query DuckDB.");

        app.MapPost("/api/chat", async (ChatRequest request, IChatClient chatClient, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Message))
            {
                return Results.BadRequest(new { error = "Message must not be empty." });
            }

            List<ChatMessage> messages =
            [
                new(ChatRole.System, "You are a helpful assistant. Always answer in English unless the user explicitly asks for another language."),
            ];
            if (request.History is not null)
            {
                foreach (var historyMessage in request.History)
                {
                    if (string.IsNullOrWhiteSpace(historyMessage.Content))
                    {
                        continue;
                    }

                    var role = historyMessage.Role?.Trim().ToLowerInvariant() switch
                    {
                        "system" => ChatRole.System,
                        "assistant" => ChatRole.Assistant,
                        _ => ChatRole.User,
                    };
                    messages.Add(new ChatMessage(role, historyMessage.Content));
                }
            }

            messages.Add(new ChatMessage(ChatRole.User, request.Message));
            var response = await chatClient.GetResponseAsync(messages, cancellationToken: cancellationToken);
            return Results.Ok(new ChatReply(response.Text));
        })
        .WithName("PostChat");

        app.MapPost("/api/ask", StartAsk)
            .WithName("PostAsk");

        app.MapGet("/api/ask/{id}", GetAsk)
            .WithName("GetAsk");

        return app;
    }

    private static IResult StartAsk(AskRequest request, AskJobStore jobs, IChatClient chatClient, IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(request.Question))
        {
            return Results.BadRequest(new { error = "Question must not be empty." });
        }

        var job = jobs.Create(request);
        _ = ProcessAskAsync(job, chatClient, configuration);
        var statusUrl = $"/api/ask/{job.Id}";
        return Results.Accepted(statusUrl, new AskJobCreated(job.Id, "processing", statusUrl));
    }

    private static IResult GetAsk(string id, AskJobStore jobs)
    {
        return jobs.TryGet(id, out var job)
            ? Results.Ok(AskJobStatus.From(job))
            : Results.NotFound(new { error = $"Unknown ask job '{id}'." });
    }

    private static async Task ProcessAskAsync(AskJob job, IChatClient chatClient, IConfiguration configuration)
    {
        try
        {
            var configuredConnectionString = configuration.GetConnectionString("analytics");
            if (string.IsNullOrWhiteSpace(configuredConnectionString))
            {
                throw new InvalidOperationException("DuckDB connection 'analytics' is not configured.");
            }

            var connectionString = ReadOnlyConnectionString(configuredConnectionString);

            using var timeout = new CancellationTokenSource(ResponseTimeout);
            var cancellationToken = timeout.Token;

            string schema;
            using (var schemaConnection = new DuckDBConnection(connectionString))
            {
                schemaConnection.Open();
                schema = BuildSchema(schemaConnection);
            }

            const string systemPrompt = """
                You are a DuckDB SQL assistant. Convert the user's question into one DuckDB query.
                Return only one SELECT or WITH statement inside a single ```sql fenced block.
                Do not modify data. Use only the tables and columns listed in the schema.
                Always write any explanation in English unless the user explicitly asks for another language.
                """;

            var userPrompt = BuildUserPrompt(schema, job.Request);
            string? lastError = null;
            string rawSql = string.Empty;

            for (var attempt = 0; attempt < 2; attempt++)
            {
                List<ChatMessage> messages =
                [
                    new(ChatRole.System, systemPrompt),
                    new(ChatRole.User, userPrompt),
                ];

                if (attempt > 0)
                {
                    messages.Add(new ChatMessage(ChatRole.User,
                        $"The previous SQL was rejected or failed: {lastError}\nReturn only a corrected SQL query."));
                }

                var sqlResponse = await chatClient.GetResponseAsync(messages, cancellationToken: cancellationToken);
                rawSql = ExtractSql(sqlResponse.Text);
                lastError = ValidateSql(rawSql);
                if (lastError is not null)
                {
                    continue;
                }

                var executableSql = EnforceLimit(rawSql);
                try
                {
                    var query = ExecuteQuery(connectionString, executableSql);
                    var answer = await SummarizeAsync(chatClient, job.Request, executableSql, query, cancellationToken);
                    job.MarkCompleted(answer, executableSql, query.Columns, query.Rows);
                    return;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    lastError = exception.Message;
                }
            }

            job.MarkFailed($"Could not produce a valid DuckDB query. Last error: {lastError}. SQL: {rawSql}");
        }
        catch (Exception exception)
        {
            job.MarkFailed(exception is OperationCanceledException
                ? $"The ask job timed out after {ResponseTimeout.TotalSeconds} seconds."
                : exception.Message);
        }
    }

    private static string BuildUserPrompt(string schema, AskRequest request)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Database schema:");
        builder.AppendLine(schema);

        if (request.History is { Count: > 0 } history)
        {
            builder.AppendLine();
            builder.AppendLine("Conversation so far:");
            foreach (var message in history)
            {
                if (!string.IsNullOrWhiteSpace(message.Content))
                {
                    builder.AppendLine($"{message.Role}: {message.Content}");
                }
            }
        }

        builder.AppendLine();
        builder.AppendLine($"Question: {request.Question}");
        builder.AppendLine("Return only the SQL in a ```sql fenced block.");
        return builder.ToString();
    }

    private static string BuildSchema(DuckDBConnection connection)
    {
        var builder = new StringBuilder();
        var tables = new List<string>();

        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT table_name FROM duckdb_tables() WHERE schema_name = 'main' ORDER BY table_name;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                tables.Add(reader.GetString(0));
            }
        }

        foreach (var table in tables.Take(MaxSchemaTables))
        {
            builder.AppendLine($"-- {table}");

            using (var command = connection.CreateCommand())
            {
                command.CommandText = $"""
                    SELECT column_name, data_type
                    FROM duckdb_columns()
                    WHERE schema_name = 'main' AND table_name = '{table.Replace("'", "''")}';
                    """;
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    builder.AppendLine($"--   {reader.GetString(0)} {reader.GetString(1)}");
                }
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText = $"SELECT * FROM {QuoteIdentifier(table)} LIMIT 3;";
                using var reader = command.ExecuteReader();
                var samples = new List<string>();
                while (reader.Read() && samples.Count < 3)
                {
                    var values = new List<string>();
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        values.Add($"{reader.GetName(i)}={FormatValue(reader.IsDBNull(i) ? null : reader.GetValue(i))}");
                    }
                    samples.Add(string.Join(", ", values));
                }

                if (samples.Count > 0)
                {
                    builder.AppendLine($"-- sample rows: {Truncate(string.Join(" | ", samples), 300)}");
                }
            }
        }

        return builder.ToString();
    }

    private static QueryResult ExecuteQuery(string connectionString, string sql)
    {
        using var connection = new DuckDBConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = (int)ResponseTimeout.TotalSeconds;
        using var reader = command.ExecuteReader();

        var columns = new List<string>();
        for (var i = 0; i < reader.FieldCount; i++)
        {
            columns.Add(reader.GetName(i));
        }

        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read() && rows.Count < MaxResultRows)
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[columns[i]] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }
            rows.Add(row);
        }

        return new QueryResult(columns, rows);
    }

    private static async Task<string> SummarizeAsync(
        IChatClient chatClient,
        AskRequest request,
        string sql,
        QueryResult query,
        CancellationToken cancellationToken)
    {
        var previewRows = query.Rows.Take(20).ToList();
        var payload = JsonSerializer.Serialize(new
        {
            question = request.Question,
            sql,
            columns = query.Columns,
            rowCount = query.Rows.Count,
            previewRows,
        });

        var response = await chatClient.GetResponseAsync(
            [
                new ChatMessage(ChatRole.System, "Answer the user's question using the SQL result below. Be concise. If the result is empty, say that no rows matched. Answer in English unless the user explicitly asks for another language."),
                new ChatMessage(ChatRole.User, payload),
            ],
            cancellationToken: cancellationToken);

        return response.Text;
    }

    private static string ExtractSql(string text)
    {
        var match = FencedSqlRegex.Match(text);
        if (match.Success)
        {
            return match.Groups[1].Value.Trim();
        }

        var selectIndex = text.IndexOf("SELECT", StringComparison.OrdinalIgnoreCase);
        var withIndex = text.IndexOf("WITH", StringComparison.OrdinalIgnoreCase);
        var start = (selectIndex, withIndex) switch
        {
            ( >= 0, >= 0) => Math.Min(selectIndex, withIndex),
            ( >= 0, < 0) => selectIndex,
            (< 0, >= 0) => withIndex,
            _ => -1,
        };

        return start >= 0 ? text[start..].Trim() : text.Trim();
    }

    private static string? ValidateSql(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return "The model returned an empty query.";
        }

        var statement = sql.Trim().TrimEnd(';').Trim();
        if (statement.Contains(';', StringComparison.Ordinal))
        {
            return "Multiple SQL statements are not allowed.";
        }

        if (!LeadingStatementRegex.IsMatch(statement))
        {
            return "Only a single SELECT or WITH query is allowed.";
        }

        if (ForbiddenRegex.IsMatch(statement))
        {
            return "The query contains a forbidden keyword or file-access function.";
        }

        return null;
    }

    private static string EnforceLimit(string sql)
    {
        var statement = sql.Trim().TrimEnd(';').Trim();
        if (LimitRegex.IsMatch(statement))
        {
            return LimitRegex.Replace(statement, match =>
            {
                var requested = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                return $"LIMIT {Math.Min(requested, MaxResultRows)}";
            });
        }

        return $"{statement} LIMIT {MaxResultRows}";
    }

    private static string ReadOnlyConnectionString(string connectionString)
    {
        var builder = new DuckDBConnectionStringBuilder { ConnectionString = connectionString };
        builder.AccessMode = DuckDBAccessMode.ReadOnly;
        return builder.ConnectionString;
    }

    private static string QuoteIdentifier(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";

    private static string FormatValue(object? value) => value switch
    {
        null => "NULL",
        DateTime dateTime => dateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        _ => Truncate(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty, 80),
    };

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "...";

    private sealed record QueryResult(List<string> Columns, List<Dictionary<string, object?>> Rows);
}

public sealed class AskJobStore
{
    private readonly ConcurrentDictionary<string, AskJob> _jobs = new(StringComparer.Ordinal);

    public AskJob Create(AskRequest request)
    {
        var job = new AskJob(Guid.NewGuid().ToString("N"), request);
        _jobs[job.Id] = job;
        return job;
    }

    public bool TryGet(string id, out AskJob job) => _jobs.TryGetValue(id, out job!);
}

public sealed class AskJob(string id, AskRequest request)
{
    public string Id { get; } = id;
    public AskRequest Request { get; } = request;
    public string Status { get; private set; } = "processing";
    public string? Answer { get; private set; }
    public string? Sql { get; private set; }
    public List<string>? Columns { get; private set; }
    public List<Dictionary<string, object?>>? Rows { get; private set; }
    public string? Error { get; private set; }

    public void MarkCompleted(string answer, string sql, List<string> columns, List<Dictionary<string, object?>> rows)
    {
        Answer = answer;
        Sql = sql;
        Columns = columns;
        Rows = rows;
        Status = "completed";
    }

    public void MarkFailed(string error)
    {
        Error = error;
        Status = "failed";
    }
}

public record ChatHistoryMessage(string Role, string Content);

public record ChatRequest(string Message, List<ChatHistoryMessage>? History = null);

public record ChatReply(string Reply);

public record AskRequest(string Question, List<ChatHistoryMessage>? History = null);

public record AskJobCreated(string Id, string Status, string Url);

public record AskJobStatus(
    string Id,
    string Status,
    string? Answer = null,
    string? Sql = null,
    List<string>? Columns = null,
    List<Dictionary<string, object?>>? Rows = null,
    string? Error = null)
{
    public static AskJobStatus From(AskJob job) => new(
        job.Id,
        job.Status,
        job.Answer,
        job.Sql,
        job.Columns,
        job.Rows,
        job.Error);
}
