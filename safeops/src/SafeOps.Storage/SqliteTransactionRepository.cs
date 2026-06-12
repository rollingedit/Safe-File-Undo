using Microsoft.Data.Sqlite;
using SafeOps.Core;

namespace SafeOps.Storage;

public sealed class SqliteTransactionRepository : ITransactionRepository
{
    private readonly SafeOpsDatabase _database;

    public SqliteTransactionRepository(SafeOpsDatabase database)
    {
        _database = database;
    }

    public void Upsert(TransactionRecord transaction)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO transactions (
                id, created_at_utc, updated_at_utc, operation_type, status, undo_status,
                source_kind, user_sid, summary_json, snapshot_bytes, pinned
            )
            VALUES (
                $id, $createdAtUtc, $updatedAtUtc, $operationType, $status, $undoStatus,
                $sourceKind, $userSid, $summaryJson, 0, 0
            )
            ON CONFLICT(id) DO UPDATE SET
                updated_at_utc = excluded.updated_at_utc,
                operation_type = excluded.operation_type,
                status = excluded.status,
                undo_status = excluded.undo_status,
                summary_json = excluded.summary_json;
            """;
        AddTransactionParameters(command, transaction);
        command.ExecuteNonQuery();
    }

    public TransactionRecord? Get(Guid id)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, created_at_utc, updated_at_utc, operation_type, status, undo_status, summary_json
            FROM transactions
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", id.ToString("D"));

        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new TransactionRecord(
            Guid.Parse(reader.GetString(0)),
            DateTimeOffset.Parse(reader.GetString(1), System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(reader.GetString(2), System.Globalization.CultureInfo.InvariantCulture),
            Enum.Parse<OperationType>(reader.GetString(3)),
            Enum.Parse<TransactionStatus>(reader.GetString(4)),
            Enum.Parse<UndoStatus>(reader.GetString(5)),
            reader.GetString(6));
    }

    public void UpdateUndoStatus(Guid id, TransactionStatus transactionStatus, UndoStatus undoStatus, DateTimeOffset updatedAtUtc)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            UPDATE transactions
            SET status = $status,
                undo_status = $undoStatus,
                updated_at_utc = $updatedAtUtc
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.Parameters.AddWithValue("$status", transactionStatus.ToString());
        command.Parameters.AddWithValue("$undoStatus", undoStatus.ToString());
        command.Parameters.AddWithValue("$updatedAtUtc", updatedAtUtc.ToString("O"));
        command.ExecuteNonQuery();
    }

    private static void AddTransactionParameters(SqliteCommand command, TransactionRecord transaction)
    {
        command.Parameters.AddWithValue("$id", transaction.Id.ToString("D"));
        command.Parameters.AddWithValue("$createdAtUtc", transaction.CreatedAtUtc.ToString("O"));
        command.Parameters.AddWithValue("$updatedAtUtc", transaction.UpdatedAtUtc.ToString("O"));
        command.Parameters.AddWithValue("$operationType", transaction.OperationType.ToString());
        command.Parameters.AddWithValue("$status", transaction.Status.ToString());
        command.Parameters.AddWithValue("$undoStatus", transaction.UndoStatus.ToString());
        command.Parameters.AddWithValue("$sourceKind", "LocalFileSystem");
        command.Parameters.AddWithValue("$userSid", "test-user");
        command.Parameters.AddWithValue("$summaryJson", transaction.Summary);
    }
}
