using SafeOps.FileSystem;

namespace SafeOps.Operations;

public sealed record FolderMergeOperationItem(
    FolderMergeItem Item,
    string? PreservedDestinationPayloadPath,
    FileSnapshot? DestinationSnapshotAfterMerge);
