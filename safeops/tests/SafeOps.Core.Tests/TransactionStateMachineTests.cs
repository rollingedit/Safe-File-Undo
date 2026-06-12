using SafeOps.Core;

namespace SafeOps.Core.Tests;

public sealed class TransactionStateMachineTests
{
    [Fact]
    public void Transition_PlannedToPreflighted_IsAllowed()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TransactionRecord transaction = NewTransaction(now);

        TransactionRecord result = TransactionStateMachine.Transition(transaction, TransactionStatus.Preflighted, now.AddSeconds(1));

        Assert.Equal(TransactionStatus.Preflighted, result.Status);
    }

    [Fact]
    public void Transition_PlannedToCompleted_IsRejected()
    {
        TransactionRecord transaction = NewTransaction(DateTimeOffset.UtcNow);

        Assert.Throws<InvalidOperationException>(
            () => TransactionStateMachine.Transition(transaction, TransactionStatus.Completed, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Transition_Completed_MarksUndoAvailable()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TransactionRecord transaction = NewTransaction(now);

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Preflighted, now.AddSeconds(1));
        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Executing, now.AddSeconds(2));
        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Completed, now.AddSeconds(3));

        Assert.Equal(UndoStatus.Available, transaction.UndoStatus);
    }

    private static TransactionRecord NewTransaction(DateTimeOffset now)
    {
        return new TransactionRecord(Guid.NewGuid(), now, now, OperationType.Delete, TransactionStatus.Planned, UndoStatus.UnavailableUnsupported, "Delete 1 item");
    }
}
