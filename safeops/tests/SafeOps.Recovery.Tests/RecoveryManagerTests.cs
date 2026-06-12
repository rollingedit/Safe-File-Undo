using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Recovery.Tests;

public sealed class RecoveryManagerTests
{
    [Fact]
    public void DetectAndMarkInterrupted_MarksAllInterruptedStatusesRecovering()
    {
        RecoveryTestStore store = RecoveryTestStore.Create();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TransactionStatus[] statuses =
        [
            TransactionStatus.Planned,
            TransactionStatus.Preflighted,
            TransactionStatus.Snapshotting,
            TransactionStatus.SnapshotComplete,
            TransactionStatus.Executing,
            TransactionStatus.UndoPlanning,
            TransactionStatus.Undoing,
            TransactionStatus.Recovering
        ];

        foreach (TransactionStatus status in statuses)
        {
            store.Transactions.Upsert(NewTransaction(now, status));
        }

        IReadOnlyList<RecoveryDecision> decisions = new RecoveryManager(store.Transactions).DetectAndMarkInterrupted(now.AddMinutes(1));

        Assert.Equal(statuses.Length, decisions.Count);
        Assert.All(decisions, decision => Assert.Equal(TransactionStatus.Recovering, decision.RecoveryStatus));
        Assert.All(decisions, decision => Assert.Equal(UndoStatus.Available, store.Transactions.Get(decision.TransactionId)?.UndoStatus));
    }

    [Theory]
    [InlineData(TransactionStatus.Planned)]
    [InlineData(TransactionStatus.Preflighted)]
    [InlineData(TransactionStatus.Snapshotting)]
    [InlineData(TransactionStatus.SnapshotComplete)]
    [InlineData(TransactionStatus.Executing)]
    [InlineData(TransactionStatus.UndoPlanning)]
    [InlineData(TransactionStatus.Undoing)]
    public void DetectAndMarkInterrupted_WithSimulatedCrashState_MarksRecovery(TransactionStatus crashStatus)
    {
        RecoveryTestStore store = RecoveryTestStore.Create();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TransactionRecord transaction = NewTransaction(now, crashStatus);
        store.Transactions.Upsert(transaction);

        IReadOnlyList<RecoveryDecision> decisions = new RecoveryManager(store.Transactions).DetectAndMarkInterrupted(now.AddMinutes(1));

        RecoveryDecision decision = Assert.Single(decisions);
        Assert.Equal(crashStatus, decision.PreviousStatus);
        TransactionRecord? stored = store.Transactions.Get(transaction.Id);
        Assert.Equal(TransactionStatus.Recovering, stored?.Status);
        Assert.Equal(transaction.UndoStatus, stored?.UndoStatus);
    }

    [Fact]
    public void DetectAndMarkInterrupted_DoesNotMarkTerminalStatuses()
    {
        RecoveryTestStore store = RecoveryTestStore.Create();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TransactionStatus[] terminalStatuses =
        [
            TransactionStatus.Completed,
            TransactionStatus.Failed,
            TransactionStatus.Recovered,
            TransactionStatus.Expired,
            TransactionStatus.Invalidated,
            TransactionStatus.NonReversible,
            TransactionStatus.Undone
        ];

        foreach (TransactionStatus status in terminalStatuses)
        {
            store.Transactions.Upsert(NewTransaction(now, status));
        }

        IReadOnlyList<RecoveryDecision> decisions = new RecoveryManager(store.Transactions).DetectAndMarkInterrupted(now.AddMinutes(1));

        Assert.Empty(decisions);
        foreach (TransactionRecord transaction in store.Transactions.ListRecent(terminalStatuses.Length))
        {
            Assert.Contains(transaction.Status, terminalStatuses);
        }
    }

    [Fact]
    public void DetectAndMarkInterrupted_ReportsRecoveringTransactionWithoutChangingTimestamp()
    {
        RecoveryTestStore store = RecoveryTestStore.Create();
        DateTimeOffset created = DateTimeOffset.UtcNow.AddMinutes(-10);
        DateTimeOffset updated = created.AddMinutes(1);
        var transaction = new TransactionRecord(
            Guid.NewGuid(),
            created,
            updated,
            OperationType.Replace,
            TransactionStatus.Recovering,
            UndoStatus.Available,
            """{"text":"Replace recovering"}""");
        store.Transactions.Upsert(transaction);

        IReadOnlyList<RecoveryDecision> decisions = new RecoveryManager(store.Transactions).DetectAndMarkInterrupted(DateTimeOffset.UtcNow);

        RecoveryDecision decision = Assert.Single(decisions);
        Assert.Equal(TransactionStatus.Recovering, decision.PreviousStatus);
        Assert.Equal(updated, store.Transactions.Get(transaction.Id)?.UpdatedAtUtc);
    }

    private static TransactionRecord NewTransaction(DateTimeOffset now, TransactionStatus status)
    {
        UndoStatus undoStatus = status switch
        {
            TransactionStatus.Expired => UndoStatus.Expired,
            TransactionStatus.Invalidated => UndoStatus.Invalidated,
            TransactionStatus.NonReversible => UndoStatus.NonReversible,
            TransactionStatus.Undone => UndoStatus.Undone,
            _ => UndoStatus.Available
        };

        return new TransactionRecord(
            Guid.NewGuid(),
            now.AddMinutes(-2),
            now.AddMinutes(-1),
            OperationType.Move,
            status,
            undoStatus,
            """{"text":"Move"}""");
    }
}
