using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Operations;

internal static class OperationFailureRecorder
{
    public static TransactionRecord MarkFailed(
        ITransactionRepository transactions,
        ITransactionStepRepository steps,
        TransactionRecord transaction,
        Guid stepId,
        TimeProvider timeProvider)
    {
        steps.UpdateStatus(stepId, "Failed");
        TransactionRecord failed = TransactionStateMachine.Transition(
            transaction,
            TransactionStatus.Failed,
            timeProvider.GetUtcNow());
        transactions.Upsert(failed);
        return failed;
    }
}
