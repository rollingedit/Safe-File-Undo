using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Recovery.Tests;

public sealed class RecoveryHealthTests
{
    [Fact]
    public void Run_WithInterruptedTransaction_ReturnsWarningAndMarksTransactionRecovering()
    {
        RecoveryTestStore store = RecoveryTestStore.Create();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var transaction = new TransactionRecord(
            Guid.NewGuid(),
            now.AddMinutes(-5),
            now.AddMinutes(-4),
            OperationType.Delete,
            TransactionStatus.Executing,
            UndoStatus.Available,
            """{"text":"Delete"}""");
        store.Transactions.Upsert(transaction);
        var checker = new SafeOpsHealthChecker(
            store.Database,
            store.HealthEvents,
            store.Transactions,
            Path.Combine(store.Root, "payloads"));

        IReadOnlyList<HealthCheckResult> results = checker.Run(now);

        HealthCheckResult recovery = Assert.Single(results, result => result.Component == "Recovery");
        Assert.Equal(HealthCheckStatus.Warning, recovery.Status);
        Assert.Equal(TransactionStatus.Recovering, store.Transactions.Get(transaction.Id)?.Status);
        Assert.Single(store.HealthEvents.ListRecent(10));
    }
}
