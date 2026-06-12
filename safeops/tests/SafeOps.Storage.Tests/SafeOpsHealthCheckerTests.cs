using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class SafeOpsHealthCheckerTests
{
    [Fact]
    public void Run_WithWritableDatabaseAndPayloadRoot_ReturnsHealthyResults()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
        database.Migrate();
        var healthEvents = new SqliteHealthEventRepository(database);
        var transactions = new SqliteTransactionRepository(database);
        var checker = new SafeOpsHealthChecker(database, healthEvents, transactions, Path.Combine(root, "payloads"));

        IReadOnlyList<HealthCheckResult> results = checker.Run(DateTimeOffset.UtcNow);

        Assert.All(results, result => Assert.Equal(HealthCheckStatus.Healthy, result.Status));
        Assert.Empty(healthEvents.ListRecent(10));
    }

    [Fact]
    public void Run_WithInterruptedTransaction_ReturnsRecoveryWarningAndLogsEvent()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
        database.Migrate();
        var healthEvents = new SqliteHealthEventRepository(database);
        var transactions = new SqliteTransactionRepository(database);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        transactions.Upsert(new TransactionRecord(
            Guid.NewGuid(),
            now.AddMinutes(-2),
            now.AddMinutes(-1),
            OperationType.Delete,
            TransactionStatus.Executing,
            UndoStatus.UnavailableUnsupported,
            """{"text":"Delete"}"""));
        var checker = new SafeOpsHealthChecker(database, healthEvents, transactions, Path.Combine(root, "payloads"));

        IReadOnlyList<HealthCheckResult> results = checker.Run(now);

        HealthCheckResult recovery = Assert.Single(results, result => result.Component == "Recovery");
        Assert.Equal(HealthCheckStatus.Warning, recovery.Status);
        Assert.Single(healthEvents.ListRecent(10));
    }
}
