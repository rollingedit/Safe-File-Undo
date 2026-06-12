namespace SafeOps.FileSystem;

public sealed record FolderMergeItem(
    FolderMergeAction Action,
    string SourcePath,
    string DestinationPath,
    string? Reason);
