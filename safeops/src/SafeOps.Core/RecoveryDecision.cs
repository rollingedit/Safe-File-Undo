namespace SafeOps.Core;

public sealed record RecoveryDecision(
    Guid TransactionId,
    TransactionStatus PreviousStatus,
    TransactionStatus RecoveryStatus,
    string Reason);
