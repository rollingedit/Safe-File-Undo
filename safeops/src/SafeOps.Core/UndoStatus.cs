namespace SafeOps.Core;

public enum UndoStatus
{
    Available,
    Expired,
    Invalidated,
    Blocked,
    Undone,
    NonReversible,
    UnavailableUnsupported
}
