using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class SqliteSettingsRepositoryTests
{
    [Fact]
    public void Set_ThenGet_RoundTripsValue()
    {
        SqliteSettingsRepository settings = CreateRepository();

        settings.Set("retention", """{"days":30}""");

        Assert.Equal("""{"days":30}""", settings.Get("retention"));
    }

    private static SqliteSettingsRepository CreateRepository()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(directory, StorageConstants.DatabaseFileName));
        database.Migrate();
        return new SqliteSettingsRepository(database);
    }
}
