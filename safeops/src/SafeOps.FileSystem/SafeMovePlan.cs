namespace SafeOps.FileSystem;

public sealed record SafeMovePlan(
    Guid TransactionId,
    string SourcePath,
    string DestinationPath,
    bool IsDirectory,
    FileSnapshot? DestinationSnapshotAfterMove,
    bool DestinationExistedBefore,
    string? PreservedDestinationPayloadPath);
