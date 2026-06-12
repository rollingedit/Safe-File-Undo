using SafeOps.Core;

namespace SafeOps.Storage;

public sealed class RecoveryManager
{
    private static readonly IReadOnlySet<TransactionStatus> InterruptedStatuses = new HashSet<TransactionStatus>
    {
        TransactionStatus.Planned,
        TransactionStatus.Preflighted,
        TransactionStatus.Snapshotting,
        TransactionStatus.SnapshotComplete,
        TransactionStatus.Executing,
        TransactionStatus.UndoPlanning,
        TransactionStatus.Undoing,
        TransactionStatus.Recovering
    };

    private readonly ITransactionRepository _transactions;

    public RecoveryManager(ITransactionRepository transactions)
    {
        _transactions = transactions;
    }

    public IReadOnlyList<RecoveryDecision> DetectAndMarkInterrupted(DateTimeOffset nowUtc)
    {
        IReadOnlyList<TransactionRecord> interrupted = _transactions.ListByStatuses(InterruptedStatuses);
        var decisions = new List<RecoveryDecision>();

        foreach (TransactionRecord transaction in interrupted)
        {
            if (transaction.Status != TransactionStatus.Recovering)
            {
                _transactions.UpdateUndoStatus(transaction.Id, TransactionStatus.Recovering, transaction.UndoStatus, nowUtc);
            }

            decisions.Add(new RecoveryDecision(
                transaction.Id,
                transaction.Status,
                TransactionStatus.Recovering,
                "Transaction was interrupted before reaching a terminal state."));
        }

        return decisions;
    }
}
