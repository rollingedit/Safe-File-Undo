namespace SafeOps.Core;

public sealed record HealthCheckResult(
    string Component,
    HealthCheckStatus Status,
    string Message);
