#:package DuckDB.NET.Data.Full@2.0.1

using DuckDB.NET.Data;

var databasePath = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal))
    ?? Path.Combine("data", "euopendatastack.duckdb");
var fresh = args.Any(arg => string.Equals(arg, "--fresh", StringComparison.OrdinalIgnoreCase));

var fullPath = Path.GetFullPath(databasePath);
var directory = Path.GetDirectoryName(fullPath);
if (!string.IsNullOrEmpty(directory))
{
    Directory.CreateDirectory(directory);
}

if (fresh && File.Exists(fullPath))
{
    File.Delete(fullPath);
}

using var connection = new DuckDBConnection($"Data Source={fullPath}");
connection.Open();

Execute(connection, """
    CREATE OR REPLACE TABLE seed_items (
        id INTEGER PRIMARY KEY,
        name VARCHAR NOT NULL,
        category VARCHAR NOT NULL,
        value DOUBLE NOT NULL,
        created_at TIMESTAMP NOT NULL
    );
    """);

Execute(connection, "DELETE FROM seed_items;");

Execute(connection, """
    INSERT INTO seed_items (id, name, category, value, created_at) VALUES
        (1, 'alpha', 'sample', 1.5, TIMESTAMP '2026-01-01 10:00:00'),
        (2, 'bravo', 'sample', 2.75, TIMESTAMP '2026-01-02 11:30:00'),
        (3, 'charlie', 'demo', 3.25, TIMESTAMP '2026-01-03 09:15:00'),
        (4, 'delta', 'demo', 4.0, TIMESTAMP '2026-01-04 16:45:00');
    """);

using var countCommand = connection.CreateCommand();
countCommand.CommandText = "SELECT COUNT(*) FROM seed_items;";
var rowCount = Convert.ToInt64(countCommand.ExecuteScalar());

Console.WriteLine($"Seeded {rowCount} rows into {fullPath}");

static void Execute(DuckDBConnection connection, string sql)
{
    using var command = connection.CreateCommand();
    command.CommandText = sql;
    command.ExecuteNonQuery();
}
