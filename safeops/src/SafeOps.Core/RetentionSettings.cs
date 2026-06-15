namespace SafeOps.Core;

public sealed record RetentionSettings(
    TimeSpan PayloadRetention,
    long PayloadQuotaBytes)
{
    public static RetentionSettings Default { get; } = new(TimeSpan.FromDays(30), 5L * 1024 * 1024 * 1024);

    public static TimeSpan DefaultInactivePayloadGrace { get; } = TimeSpan.FromMinutes(10);
}
