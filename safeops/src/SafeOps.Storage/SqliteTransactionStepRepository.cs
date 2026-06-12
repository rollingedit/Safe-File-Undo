using Microsoft.Data.Sqlite;
using SafeOps.Core;

namespace SafeOps.Storage;

public sealed class SqliteTransactionStepRepository : ITransactionStepRepository
{
    private readonly SafeOpsDatabase _database;

    public SqliteTransactionStepRepository(SafeOpsDatabase database)
    {
        _database = database;
    }

    public void Add(TransactionStepRecord step)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO transaction_steps (
                id, transaction_id, step_order, step_type, from_path, to_path, payload_path, status
            )
            VALUES ($id, $transactionId, $stepOrder, $stepType, $fromPath, $toPath, $payloadPath, $status);
            """;
        command.Parameters.AddWithValue("$id", step.Id.ToString("D"));
        command.Parameters.AddWithValue("$transactionId", step.TransactionId.ToString("D"));
        command.Parameters.AddWithValue("$stepOrder", step.StepOrder);
        command.Parameters.AddWithValue("$stepType", step.StepType);
        command.Parameters.AddWithValue("$fromPath", (object?)step.FromPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$toPath", (object?)step.ToPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$payloadPath", (object?)step.PayloadPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", step.Status);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<TransactionStepRecord> List(Guid transactionId)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, transaction_id, step_order, step_type, status, from_path, to_path, payload_path
            FROM transaction_steps
            WHERE transaction_id = $transactionId
            ORDER BY step_order;
            """;
        command.Parameters.AddWithValue("$transactionId", transactionId.ToString("D"));

        var steps = new List<TransactionStepRecord>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            steps.Add(new TransactionStepRecord(
                Guid.Parse(reader.GetString(0)),
                Guid.Parse(reader.GetString(1)),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return steps;
    }

    public void UpdateStatus(Guid stepId, string status)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE transaction_steps SET status = $status WHERE id = $id;";
        command.Parameters.AddWithValue("$id", stepId.ToString("D"));
        command.Parameters.AddWithValue("$status", status);
        command.ExecuteNonQuery();
    }
}
