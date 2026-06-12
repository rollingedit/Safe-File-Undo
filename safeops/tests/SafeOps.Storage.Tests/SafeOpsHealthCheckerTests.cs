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
        var checker = new SafeOpsHealthChecker(database, healthEvents, Path.Combine(root, "payloads"));

        IReadOnlyList<HealthCheckResult> results = checker.Run(DateTimeOffset.UtcNow);

        Assert.All(results, result => Assert.Equal(HealthCheckStatus.Healthy, result.Status));
        Assert.Empty(healthEvents.ListRecent(10));
    }
}
