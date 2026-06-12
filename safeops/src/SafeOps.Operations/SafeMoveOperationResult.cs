using SafeOps.Core;
using SafeOps.FileSystem;

namespace SafeOps.Operations;

public sealed record SafeMoveOperationResult(
    TransactionRecord Transaction,
    SafeMovePlan Plan);
