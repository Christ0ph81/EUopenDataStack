using DuckDB.NET.Data;

namespace app.ApiService.Tests;

public sealed class DuckDbSeedTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        $"app.ApiService.Tests-{Guid.NewGuid():N}");
    private readonly string _databasePath;

    public DuckDbSeedTests()
    {
        Directory.CreateDirectory(_tempDirectory);
        _databasePath = Path.Combine(_tempDirectory, "dummy.duckdb");
    }

    [Fact]
    public void CreateDatabase_CreatesFileAndSeedsDummyData()
    {
        using (var connection = new DuckDBConnection($"Data Source={_databasePath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();

            command.CommandText = "CREATE TABLE dummy (id INTEGER PRIMARY KEY, name VARCHAR NOT NULL);";
            command.ExecuteNonQuery();

            command.CommandText = "INSERT INTO dummy (id, name) VALUES (1, 'first'), (2, 'second');";
            command.ExecuteNonQuery();
        }

        Assert.True(File.Exists(_databasePath));

        using var readConnection = new DuckDBConnection($"Data Source={_databasePath}");
        readConnection.Open();
        using var readCommand = readConnection.CreateCommand();
        readCommand.CommandText = "SELECT id, name FROM dummy ORDER BY id;";
        using var reader = readCommand.ExecuteReader();

        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.Equal("first", reader.GetString(1));

        Assert.True(reader.Read());
        Assert.Equal(2, reader.GetInt32(0));
        Assert.Equal("second", reader.GetString(1));

        Assert.False(reader.Read());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
