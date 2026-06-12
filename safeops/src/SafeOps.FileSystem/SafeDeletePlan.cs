namespace SafeOps.FileSystem;

public sealed record SafeDeletePlan(
    Guid TransactionId,
    string OriginalPath,
    string PayloadPath,
    bool IsDirectory,
    long Bytes);
