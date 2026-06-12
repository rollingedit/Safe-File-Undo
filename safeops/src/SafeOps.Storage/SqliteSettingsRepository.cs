using Microsoft.Data.Sqlite;

namespace SafeOps.Storage;

public sealed class SqliteSettingsRepository : ISettingsRepository
{
    private readonly SafeOpsDatabase _database;

    public SqliteSettingsRepository(SafeOpsDatabase database)
    {
        _database = database;
    }

    public void Set(string key, string valueJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(valueJson);

        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO settings (key, value_json)
            VALUES ($key, $valueJson)
            ON CONFLICT(key) DO UPDATE SET value_json = excluded.value_json;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$valueJson", valueJson);
        command.ExecuteNonQuery();
    }

    public string? Get(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT value_json FROM settings WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }
}
