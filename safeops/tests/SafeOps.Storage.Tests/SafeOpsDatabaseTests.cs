using Microsoft.Data.Sqlite;
using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class SafeOpsDatabaseTests
{
    [Fact]
    public void Migrate_CreatesInitialSchema()
    {
        string path = CreateDatabasePath();
        var database = new SafeOpsDatabase(path);

        database.Migrate();

        Assert.Equal(StorageConstants.CurrentSchemaVersion, database.GetCurrentSchemaVersion());
    }

    [Fact]
    public void Migrate_AddsTransactionItemModifiedAfterColumn()
    {
        string path = CreateDatabasePath();
        var database = new SafeOpsDatabase(path);

        database.Migrate();

        using SqliteConnection connection = database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT modified_utc_after FROM transaction_items LIMIT 0;";
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Migrate_AddsActiveUndoEntriesTable()
    {
        string path = CreateDatabasePath();
        var database = new SafeOpsDatabase(path);

        database.Migrate();

        using SqliteConnection connection = database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT session_id, transaction_id, sequence, created_at_utc FROM active_undo_entries LIMIT 0;";
        command.ExecuteNonQuery();
    }

    [Fact]
    public void OpenConnection_EnablesWalJournalMode()
    {
        string path = CreateDatabasePath();
        var database = new SafeOpsDatabase(path);
        database.Migrate();

        using SqliteConnection connection = database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";

        Assert.Equal("wal", Assert.IsType<string>(command.ExecuteScalar()));
    }

    private static string CreateDatabasePath()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        return Path.Combine(directory, StorageConstants.DatabaseFileName);
    }
}
