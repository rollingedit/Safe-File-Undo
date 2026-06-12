namespace SafeOps.Operations;

public sealed record FolderMergeOperationPlan(
    Guid TransactionId,
    string SourceDirectory,
    string DestinationDirectory,
    IReadOnlyList<FolderMergeOperationItem> Items);
