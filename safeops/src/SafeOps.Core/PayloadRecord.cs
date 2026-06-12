namespace SafeOps.Core;

public sealed record PayloadRecord(
    Guid Id,
    Guid TransactionId,
    string Path,
    long Bytes,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    bool Pinned,
    string Status);
