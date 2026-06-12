using SafeOps.Core;

namespace SafeOps.Operations;

public sealed record FolderMergeOperationResult(
    TransactionRecord Transaction,
    FolderMergeOperationPlan Plan);
