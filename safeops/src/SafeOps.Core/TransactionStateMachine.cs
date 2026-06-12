namespace SafeOps.Core;

public static class TransactionStateMachine
{
    private static readonly IReadOnlyDictionary<TransactionStatus, TransactionStatus[]> AllowedTransitions =
        new Dictionary<TransactionStatus, TransactionStatus[]>
        {
            [TransactionStatus.Planned] = [TransactionStatus.Preflighted, TransactionStatus.Failed, TransactionStatus.NonReversible],
            [TransactionStatus.Preflighted] = [TransactionStatus.Snapshotting, TransactionStatus.Executing, TransactionStatus.Failed, TransactionStatus.NonReversible],
            [TransactionStatus.Snapshotting] = [TransactionStatus.SnapshotComplete, TransactionStatus.Failed, TransactionStatus.Recovering],
            [TransactionStatus.SnapshotComplete] = [TransactionStatus.Executing, TransactionStatus.Failed, TransactionStatus.Recovering],
            [TransactionStatus.Executing] = [TransactionStatus.Completed, TransactionStatus.Failed, TransactionStatus.Recovering],
            [TransactionStatus.Completed] = [TransactionStatus.UndoPlanning, TransactionStatus.Expired, TransactionStatus.Invalidated],
            [TransactionStatus.UndoPlanning] = [TransactionStatus.Undoing, TransactionStatus.Invalidated, TransactionStatus.Failed],
            [TransactionStatus.Undoing] = [TransactionStatus.Undone, TransactionStatus.Failed, TransactionStatus.Recovering],
            [TransactionStatus.Failed] = [TransactionStatus.Recovering],
            [TransactionStatus.Recovering] = [TransactionStatus.Recovered, TransactionStatus.Completed, TransactionStatus.Undone, TransactionStatus.Failed],
            [TransactionStatus.Recovered] = [TransactionStatus.Completed, TransactionStatus.Invalidated],
            [TransactionStatus.Expired] = [],
            [TransactionStatus.Invalidated] = [],
            [TransactionStatus.NonReversible] = [],
            [TransactionStatus.Undone] = []
        };

    public static bool CanTransition(TransactionStatus from, TransactionStatus to)
    {
        return AllowedTransitions.TryGetValue(from, out TransactionStatus[]? allowed) && allowed.Contains(to);
    }

    public static TransactionRecord Transition(TransactionRecord transaction, TransactionStatus next, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        if (!CanTransition(transaction.Status, next))
        {
            throw new InvalidOperationException($"Invalid transaction transition: {transaction.Status} -> {next}.");
        }

        UndoStatus nextUndo = next switch
        {
            TransactionStatus.Completed => UndoStatus.Available,
            TransactionStatus.Expired => UndoStatus.Expired,
            TransactionStatus.Invalidated => UndoStatus.Invalidated,
            TransactionStatus.NonReversible => UndoStatus.NonReversible,
            TransactionStatus.Undone => UndoStatus.Undone,
            _ => transaction.UndoStatus
        };

        return transaction with
        {
            Status = next,
            UndoStatus = nextUndo,
            UpdatedAtUtc = nowUtc
        };
    }
}
