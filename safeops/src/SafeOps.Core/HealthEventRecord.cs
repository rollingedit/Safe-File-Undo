namespace SafeOps.Core;

public sealed record HealthEventRecord(
    Guid Id,
    DateTimeOffset CreatedAtUtc,
    string Severity,
    string Component,
    string Message,
    string? DetailsJson);
