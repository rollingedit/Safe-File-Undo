namespace SafeOps.Core;

public sealed record TransactionItemRecord(
    Guid Id,
    Guid TransactionId,
    string ItemKind,
    string? SourcePath,
    string? DestinationPath,
    string Status,
    string? Reason);
