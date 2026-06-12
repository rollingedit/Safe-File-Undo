using SafeOps.Core;
using SafeOps.FileSystem;

namespace SafeOps.Operations;

public sealed record SafeReplaceOperationResult(
    TransactionRecord Transaction,
    SafeCopyPlan Plan);
