using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class RecoveryManagerTests
{
    [Fact]
    public void DetectAndMarkInterrupted_MarksExecutingTransactionRecovering()
    {
        SqliteTransactionRepository repository = CreateRepository();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var transaction = new TransactionRecord(
            Guid.NewGuid(),
            now.AddMinutes(-5),
            now.AddMinutes(-4),
            OperationType.Move,
            TransactionStatus.Executing,
            UndoStatus.UnavailableUnsupported,
            """{"text":"Move"}""");
        repository.Upsert(transaction);
        var recovery = new RecoveryManager(repository);

        IReadOnlyList<RecoveryDecision> decisions = recovery.DetectAndMarkInterrupted(now);

        RecoveryDecision decision = Assert.Single(decisions);
        Assert.Equal(transaction.Id, decision.TransactionId);
        Assert.Equal(TransactionStatus.Executing, decision.PreviousStatus);
        Assert.Equal(TransactionStatus.Recovering, repository.Get(transaction.Id)?.Status);
    }

    [Fact]
    public void DetectAndMarkInterrupted_IgnoresCompletedTransaction()
    {
        SqliteTransactionRepository repository = CreateRepository();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        repository.Upsert(new TransactionRecord(
            Guid.NewGuid(),
            now,
            now,
            OperationType.Copy,
            TransactionStatus.Completed,
            UndoStatus.Available,
            """{"text":"Copy"}"""));

        IReadOnlyList<RecoveryDecision> decisions = new RecoveryManager(repository).DetectAndMarkInterrupted(now);

        Assert.Empty(decisions);
    }

    private static SqliteTransactionRepository CreateRepository()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(directory, StorageConstants.DatabaseFileName));
        database.Migrate();
        return new SqliteTransactionRepository(database);
    }
}
