namespace SafeOps.FileSystem;

public sealed record SafeCopyPlan(
    Guid TransactionId,
    string SourcePath,
    string DestinationPath,
    bool IsDirectory,
    bool DestinationExistedBefore,
    string? PreservedDestinationPayloadPath,
    FileSnapshot? DestinationSnapshotAfterCopy);
