using Microsoft.Data.Sqlite;
using SafeOps.Core;

namespace SafeOps.Storage;

public sealed class SqliteHealthEventRepository : IHealthEventRepository
{
    private readonly SafeOpsDatabase _database;

    public SqliteHealthEventRepository(SafeOpsDatabase database)
    {
        _database = database;
    }

    public void Add(HealthEventRecord healthEvent)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO health_events (
                id, created_at_utc, severity, component, message, details_json
            )
            VALUES ($id, $createdAtUtc, $severity, $component, $message, $detailsJson);
            """;
        command.Parameters.AddWithValue("$id", healthEvent.Id.ToString("D"));
        command.Parameters.AddWithValue("$createdAtUtc", healthEvent.CreatedAtUtc.ToString("O"));
        command.Parameters.AddWithValue("$severity", healthEvent.Severity);
        command.Parameters.AddWithValue("$component", healthEvent.Component);
        command.Parameters.AddWithValue("$message", healthEvent.Message);
        command.Parameters.AddWithValue("$detailsJson", (object?)healthEvent.DetailsJson ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<HealthEventRecord> ListRecent(int limit)
    {
        if (limit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be positive.");
        }

        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, created_at_utc, severity, component, message, details_json
            FROM health_events
            ORDER BY created_at_utc DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var events = new List<HealthEventRecord>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            events.Add(new HealthEventRecord(
                Guid.Parse(reader.GetString(0)),
                DateTimeOffset.Parse(reader.GetString(1), System.Globalization.CultureInfo.InvariantCulture),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return events;
    }
}
