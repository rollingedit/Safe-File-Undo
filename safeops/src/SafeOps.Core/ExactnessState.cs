namespace SafeOps.Core;

public sealed record ExactnessState
{
    private ExactnessState(bool exactUndoAvailable, UndoStatus undoStatus, string? reason)
    {
        ExactUndoAvailable = exactUndoAvailable;
        UndoStatus = undoStatus;
        Reason = reason;
    }

    public bool ExactUndoAvailable { get; }

    public UndoStatus UndoStatus { get; }

    public string? Reason { get; }

    public static ExactnessState Available() => new(true, UndoStatus.Available, null);

    public static ExactnessState NonReversible(string reason) => new(false, UndoStatus.NonReversible, RequireReason(reason));

    public static ExactnessState Unavailable(UndoStatus status, string reason)
    {
        if (status == UndoStatus.Available)
        {
            throw new ArgumentOutOfRangeException(nameof(status), "Available exactness cannot have an unavailable reason.");
        }

        return new ExactnessState(false, status, RequireReason(reason));
    }

    private static string RequireReason(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Unavailable or non-reversible operations require an exact reason.", nameof(reason));
        }

        return reason.Trim();
    }
}
