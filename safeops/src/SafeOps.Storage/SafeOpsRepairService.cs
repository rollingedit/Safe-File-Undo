using SafeOps.Core;

namespace SafeOps.Storage;

public sealed class SafeOpsRepairService
{
    private readonly SafeOpsDatabase _database;
    private readonly string _payloadRoot;

    public SafeOpsRepairService(SafeOpsDatabase database, string payloadRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadRoot);
        _database = database;
        _payloadRoot = payloadRoot;
    }

    public IReadOnlyList<RepairResult> Repair()
    {
        var results = new List<RepairResult>
        {
            RepairDatabase(),
            RepairPayloadRoot()
        };

        return results;
    }

    private RepairResult RepairDatabase()
    {
        try
        {
            _database.Migrate();
            return new RepairResult("SQLite", true, "Database migrations completed.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return new RepairResult("SQLite", false, $"Database repair failed: {ex.Message}");
        }
    }

    private RepairResult RepairPayloadRoot()
    {
        try
        {
            Directory.CreateDirectory(_payloadRoot);
            string probe = Path.Combine(_payloadRoot, $".safeops-repair-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "safeops");
            File.Delete(probe);
            return new RepairResult("PayloadStore", true, "Payload store exists and is writable.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new RepairResult("PayloadStore", false, $"Payload store repair failed: {ex.Message}");
        }
    }
}
