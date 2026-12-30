namespace app.Web.Services;

public class ChatApiClient(HttpClient httpClient)
{
    public async Task<string> SendMessageAsync(string message, IEnumerable<ChatMessage> history, CancellationToken cancellationToken = default)
    {
        var request = new ChatRequest(
            message,
            history.Select(message => new ChatHistoryMessage(message.Role, message.Content)).ToList());

        using var response = await httpClient.PostAsJsonAsync("/api/chat", request, cancellationToken);
        response.EnsureSuccessStatusCode();

        var reply = await response.Content.ReadFromJsonAsync<ChatReply>(cancellationToken);
        return reply?.Reply ?? string.Empty;
    }

    public async Task<AskReply> AskAsync(string question, IEnumerable<ChatMessage> history, CancellationToken cancellationToken = default)
    {
        var request = new AskRequest(
            question,
            history.Select(message => new ChatHistoryMessage(message.Role, message.Content)).ToList());

        using var response = await httpClient.PostAsJsonAsync("/api/ask", request, cancellationToken);
        response.EnsureSuccessStatusCode();

        if ((int)response.StatusCode == 202)
        {
            var created = await response.Content.ReadFromJsonAsync<AskJobCreated>(cancellationToken)
                ?? throw new InvalidOperationException("The API returned an empty ask job response.");
            return await PollAskAsync(created.Id, cancellationToken);
        }

        var reply = await response.Content.ReadFromJsonAsync<AskReply>(cancellationToken);
        return reply ?? throw new InvalidOperationException("The API returned an empty ask response.");
    }

    private async Task<AskReply> PollAskAsync(string id, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(6);

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var response = await httpClient.GetAsync($"/api/ask/{id}", cancellationToken);
            response.EnsureSuccessStatusCode();

            var status = await response.Content.ReadFromJsonAsync<AskJobStatus>(cancellationToken)
                ?? throw new InvalidOperationException("The API returned an empty ask status response.");

            if (status.Status == "completed")
            {
                return new AskReply(status.Answer ?? string.Empty, status.Sql ?? string.Empty, status.Columns ?? [], status.Rows ?? []);
            }

            if (status.Status == "failed")
            {
                throw new InvalidOperationException(status.Error ?? "The ask job failed.");
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }

        throw new TimeoutException("The ask job did not complete in time.");
    }
}

public record ChatMessage(string Role, string Content, string? Sql = null);

public record ChatHistoryMessage(string Role, string Content);

public record ChatRequest(string Message, List<ChatHistoryMessage>? History = null);

public record ChatReply(string Reply);

public record AskRequest(string Question, List<ChatHistoryMessage>? History = null);

public record AskReply(string Answer, string Sql, List<string> Columns, List<Dictionary<string, object?>> Rows);

public record AskJobCreated(string Id, string Status, string Url);

public record AskJobStatus(
    string Id,
    string Status,
    string? Answer = null,
    string? Sql = null,
    List<string>? Columns = null,
    List<Dictionary<string, object?>>? Rows = null,
    string? Error = null);
