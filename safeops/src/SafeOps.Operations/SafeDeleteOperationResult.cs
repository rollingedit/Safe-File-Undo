using SafeOps.Core;
using SafeOps.FileSystem;

namespace SafeOps.Operations;

public sealed record SafeDeleteOperationResult(
    TransactionRecord Transaction,
    SafeDeletePlan Plan);
