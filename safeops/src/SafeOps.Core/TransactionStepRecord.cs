namespace SafeOps.Core;

public sealed record TransactionStepRecord(
    Guid Id,
    Guid TransactionId,
    int StepOrder,
    string StepType,
    string Status,
    string? FromPath,
    string? ToPath,
    string? PayloadPath);
