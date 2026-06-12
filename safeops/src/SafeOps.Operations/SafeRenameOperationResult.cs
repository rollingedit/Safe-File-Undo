using SafeOps.Core;
using SafeOps.FileSystem;

namespace SafeOps.Operations;

public sealed record SafeRenameOperationResult(
    TransactionRecord Transaction,
    SafeMovePlan Plan);
