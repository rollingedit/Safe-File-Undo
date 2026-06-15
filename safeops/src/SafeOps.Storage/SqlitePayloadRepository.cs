using Microsoft.Data.Sqlite;
using SafeOps.Core;

namespace SafeOps.Storage;

public sealed class SqlitePayloadRepository : IPayloadRepository
{
    private readonly SafeOpsDatabase _database;

    public SqlitePayloadRepository(SafeOpsDatabase database)
    {
        _database = database;
    }

    public void Upsert(PayloadRecord payload)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO payloads (
                id, transaction_id, path, bytes, created_at_utc, expires_at_utc, pinned, status
            )
            VALUES (
                $id, $transactionId, $path, $bytes, $createdAtUtc, $expiresAtUtc, $pinned, $status
            )
            ON CONFLICT(id) DO UPDATE SET
                path = excluded.path,
                bytes = excluded.bytes,
                expires_at_utc = excluded.expires_at_utc,
                pinned = excluded.pinned,
                status = excluded.status;
            """;
        AddParameters(command, payload);
        command.ExecuteNonQuery();
    }

    public PayloadRecord? Get(Guid id)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, transaction_id, path, bytes, created_at_utc, expires_at_utc, pinned, status
            FROM payloads
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", id.ToString("D"));

        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadPayload(reader) : null;
    }

    public IReadOnlyList<PayloadRecord> ListByTransaction(Guid transactionId)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, transaction_id, path, bytes, created_at_utc, expires_at_utc, pinned, status
            FROM payloads
            WHERE transaction_id = $transactionId
            ORDER BY created_at_utc;
            """;
        command.Parameters.AddWithValue("$transactionId", transactionId.ToString("D"));
        return ReadAll(command);
    }

    public IReadOnlyList<PayloadRecord> ListPurgeCandidates(DateTimeOffset nowUtc)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, transaction_id, path, bytes, created_at_utc, expires_at_utc, pinned, status
            FROM payloads
            WHERE pinned = 0
              AND status = 'Active'
              AND expires_at_utc IS NOT NULL
              AND expires_at_utc <= $nowUtc
            ORDER BY expires_at_utc, created_at_utc;
            """;
        command.Parameters.AddWithValue("$nowUtc", nowUtc.ToString("O"));
        return ReadAll(command);
    }

    public IReadOnlyList<PayloadRecord> ListByStatuses(IReadOnlySet<string> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        if (statuses.Count == 0)
        {
            return [];
        }

        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        string[] parameterNames = statuses.Select((_, index) => $"$status{index}").ToArray();
        command.CommandText = $"""
            SELECT id, transaction_id, path, bytes, created_at_utc, expires_at_utc, pinned, status
            FROM payloads
            WHERE status IN ({string.Join(", ", parameterNames)})
            ORDER BY expires_at_utc, created_at_utc;
            """;

        int index = 0;
        foreach (string status in statuses)
        {
            command.Parameters.AddWithValue(parameterNames[index], status);
            index++;
        }

        return ReadAll(command);
    }

    public IReadOnlyList<PayloadRecord> ListUnpinnedActiveByCreated()
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, transaction_id, path, bytes, created_at_utc, expires_at_utc, pinned, status
            FROM payloads
            WHERE pinned = 0
              AND status = 'Active'
            ORDER BY created_at_utc, expires_at_utc;
            """;
        return ReadAll(command);
    }

    public long GetUnpinnedActiveBytes()
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(SUM(bytes), 0) FROM payloads WHERE pinned = 0 AND status = 'Active';";
        object? value = command.ExecuteScalar();
        return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    public void UpdateExpiration(Guid id, DateTimeOffset? expiresAtUtc)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE payloads SET expires_at_utc = $expiresAtUtc WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.Parameters.AddWithValue("$expiresAtUtc", expiresAtUtc is null ? DBNull.Value : expiresAtUtc.Value.ToString("O"));
        command.ExecuteNonQuery();
    }

    public void UpdateStatus(Guid id, string status)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE payloads SET status = $status WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.Parameters.AddWithValue("$status", status);
        command.ExecuteNonQuery();
    }

    private static IReadOnlyList<PayloadRecord> ReadAll(SqliteCommand command)
    {
        var payloads = new List<PayloadRecord>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            payloads.Add(ReadPayload(reader));
        }

        return payloads;
    }

    private static PayloadRecord ReadPayload(SqliteDataReader reader)
    {
        return new PayloadRecord(
            Guid.Parse(reader.GetString(0)),
            Guid.Parse(reader.GetString(1)),
            reader.GetString(2),
            reader.GetInt64(3),
            DateTimeOffset.Parse(reader.GetString(4), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(5) ? null : DateTimeOffset.Parse(reader.GetString(5), System.Globalization.CultureInfo.InvariantCulture),
            reader.GetInt32(6) != 0,
            reader.GetString(7));
    }

    private static void AddParameters(SqliteCommand command, PayloadRecord payload)
    {
        command.Parameters.AddWithValue("$id", payload.Id.ToString("D"));
        command.Parameters.AddWithValue("$transactionId", payload.TransactionId.ToString("D"));
        command.Parameters.AddWithValue("$path", payload.Path);
        command.Parameters.AddWithValue("$bytes", payload.Bytes);
        command.Parameters.AddWithValue("$createdAtUtc", payload.CreatedAtUtc.ToString("O"));
        command.Parameters.AddWithValue("$expiresAtUtc", payload.ExpiresAtUtc is null ? DBNull.Value : payload.ExpiresAtUtc.Value.ToString("O"));
        command.Parameters.AddWithValue("$pinned", payload.Pinned ? 1 : 0);
        command.Parameters.AddWithValue("$status", payload.Status);
    }
}
