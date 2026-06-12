namespace SafeOps.FileSystem;

public sealed record PathSupportResult(PathSupportStatus Status, string Path, string? Reason)
{
    public bool SupportsExactUndo => Status == PathSupportStatus.SupportedExact;
}
