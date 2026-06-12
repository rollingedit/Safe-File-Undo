using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class SqliteTransactionStepRepositoryTests
{
    [Fact]
    public void Add_ThenList_ReturnsStepsInOrder()
    {
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps) = CreateRepositories();
        Guid transactionId = CreateTransaction(transactions);

        steps.Add(new TransactionStepRecord(Guid.NewGuid(), transactionId, 2, "Move", "Pending", "b", "c", null));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), transactionId, 1, "Snapshot", "Completed", "a", "b", "payload"));

        IReadOnlyList<TransactionStepRecord> stored = steps.List(transactionId);

        Assert.Equal(2, stored.Count);
        Assert.Equal(1, stored[0].StepOrder);
        Assert.Equal("Snapshot", stored[0].StepType);
        Assert.Equal(2, stored[1].StepOrder);
    }

    [Fact]
    public void UpdateStatus_ChangesStepStatus()
    {
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps) = CreateRepositories();
        Guid transactionId = CreateTransaction(transactions);
        Guid stepId = Guid.NewGuid();
        steps.Add(new TransactionStepRecord(stepId, transactionId, 1, "Move", "Pending", "a", "b", null));

        steps.UpdateStatus(stepId, "Completed");

        Assert.Equal("Completed", steps.List(transactionId)[0].Status);
    }

    private static Guid CreateTransaction(SqliteTransactionRepository repository)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid transactionId = Guid.NewGuid();
        repository.Upsert(new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.Move,
            TransactionStatus.Planned,
            UndoStatus.UnavailableUnsupported,
            """{"text":"Move 1 item"}"""));
        return transactionId;
    }

    private static (SqliteTransactionRepository Transactions, SqliteTransactionStepRepository Steps) CreateRepositories()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(directory, StorageConstants.DatabaseFileName));
        database.Migrate();
        return (new SqliteTransactionRepository(database), new SqliteTransactionStepRepository(database));
    }
}
