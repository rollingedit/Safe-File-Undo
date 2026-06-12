using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class SqliteHealthEventRepositoryTests
{
    [Fact]
    public void Add_ThenListRecent_ReturnsNewestFirst()
    {
        SqliteHealthEventRepository repository = CreateRepository();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        repository.Add(new HealthEventRecord(Guid.NewGuid(), now.AddMinutes(-1), "Warning", "A", "Old", null));
        repository.Add(new HealthEventRecord(Guid.NewGuid(), now, "Failed", "B", "New", """{"x":1}"""));

        IReadOnlyList<HealthEventRecord> events = repository.ListRecent(2);

        Assert.Equal("New", events[0].Message);
        Assert.Equal("Old", events[1].Message);
    }

    private static SqliteHealthEventRepository CreateRepository()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(directory, StorageConstants.DatabaseFileName));
        database.Migrate();
        return new SqliteHealthEventRepository(database);
    }
}
