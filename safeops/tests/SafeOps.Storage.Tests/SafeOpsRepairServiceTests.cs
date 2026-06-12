using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class SafeOpsRepairServiceTests
{
    [Fact]
    public void Repair_CreatesDatabaseAndPayloadRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        string databasePath = Path.Combine(root, "data", StorageConstants.DatabaseFileName);
        string payloadRoot = Path.Combine(root, "payloads");
        var database = new SafeOpsDatabase(databasePath);
        var repair = new SafeOpsRepairService(database, payloadRoot);

        IReadOnlyList<RepairResult> results = repair.Repair();

        Assert.All(results, result => Assert.True(result.Repaired));
        Assert.True(File.Exists(databasePath));
        Assert.True(Directory.Exists(payloadRoot));
        Assert.Equal(StorageConstants.CurrentSchemaVersion, database.GetCurrentSchemaVersion());
    }
}
