namespace SafeOps.Core;

public enum TransactionStatus
{
    Planned,
    Preflighted,
    Snapshotting,
    SnapshotComplete,
    Executing,
    Completed,
    UndoPlanning,
    Undoing,
    Undone,
    Failed,
    Recovering,
    Recovered,
    Expired,
    Invalidated,
    NonReversible
}
