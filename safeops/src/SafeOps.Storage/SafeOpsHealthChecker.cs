using SafeOps.Core;

namespace SafeOps.Storage;

public sealed class SafeOpsHealthChecker
{
    private readonly SafeOpsDatabase _database;
    private readonly IHealthEventRepository _healthEvents;
    private readonly ITransactionRepository _transactions;
    private readonly string _payloadRoot;

    public SafeOpsHealthChecker(
        SafeOpsDatabase database,
        IHealthEventRepository healthEvents,
        ITransactionRepository transactions,
        string payloadRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadRoot);
        _database = database;
        _healthEvents = healthEvents;
        _transactions = transactions;
        _payloadRoot = payloadRoot;
    }

    public IReadOnlyList<HealthCheckResult> Run(DateTimeOffset nowUtc)
    {
        var results = new List<HealthCheckResult>
        {
            CheckDatabase(),
            CheckPayloadRoot(),
            CheckInterruptedTransactions(nowUtc)
        };

        foreach (HealthCheckResult result in results.Where(result => result.Status != HealthCheckStatus.Healthy))
        {
            _healthEvents.Add(new HealthEventRecord(
                Guid.NewGuid(),
                nowUtc,
                result.Status.ToString(),
                result.Component,
                result.Message,
                null));
        }

        return results;
    }

    private HealthCheckResult CheckDatabase()
    {
        try
        {
            _database.Migrate();
            int version = _database.GetCurrentSchemaVersion();
            return version >= StorageConstants.InitialSchemaVersion
                ? new HealthCheckResult("SQLite", HealthCheckStatus.Healthy, "Database is readable and migrated.")
                : new HealthCheckResult("SQLite", HealthCheckStatus.Failed, "Database schema is not migrated.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return new HealthCheckResult("SQLite", HealthCheckStatus.Failed, $"Database check failed: {ex.Message}");
        }
    }

    private HealthCheckResult CheckPayloadRoot()
    {
        try
        {
            Directory.CreateDirectory(_payloadRoot);
            string probe = Path.Combine(_payloadRoot, $".safeops-health-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "safeops");
            File.Delete(probe);
            return new HealthCheckResult("PayloadStore", HealthCheckStatus.Healthy, "Payload store is writable.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HealthCheckResult("PayloadStore", HealthCheckStatus.Failed, $"Payload store check failed: {ex.Message}");
        }
    }

    private HealthCheckResult CheckInterruptedTransactions(DateTimeOffset nowUtc)
    {
        IReadOnlyList<RecoveryDecision> decisions = new RecoveryManager(_transactions).DetectAndMarkInterrupted(nowUtc);
        return decisions.Count == 0
            ? new HealthCheckResult("Recovery", HealthCheckStatus.Healthy, "No interrupted transactions found.")
            : new HealthCheckResult("Recovery", HealthCheckStatus.Warning, $"{decisions.Count} interrupted transaction(s) need recovery review.");
    }
}
