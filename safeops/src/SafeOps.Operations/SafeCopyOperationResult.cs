using SafeOps.Core;
using SafeOps.FileSystem;

namespace SafeOps.Operations;

public sealed record SafeCopyOperationResult(
    TransactionRecord Transaction,
    SafeCopyPlan Plan);
