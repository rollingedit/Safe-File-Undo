namespace SafeOps.Core;

public sealed record TransactionRecord(
    Guid Id,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    OperationType OperationType,
    TransactionStatus Status,
    UndoStatus UndoStatus,
    string Summary);
