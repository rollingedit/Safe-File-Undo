using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class SqliteTransactionItemRepositoryTests
{
    [Fact]
    public void Add_And_List_PersistsMoveUndoMetadata()
    {
        string databasePath = CreateDatabasePath();
        var database = new SafeOpsDatabase(databasePath);
        database.Migrate();
        var repository = new SqliteTransactionItemRepository(database);
        var transactions = new SqliteTransactionRepository(database);
        Guid transactionId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        transactions.Upsert(new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.Move,
            TransactionStatus.Completed,
            UndoStatus.Available,
            """{"text":"Move"}"""));
        DateTimeOffset modifiedAfter = DateTimeOffset.UtcNow;
        var item = new TransactionItemRecord(
            Guid.NewGuid(),
            transactionId,
            "File",
            "C:\\source.txt",
            "C:\\destination.txt",
            "C:\\source.txt",
            "C:\\destination.txt",
            null,
            true,
            false,
            null,
            15,
            null,
            null,
            modifiedAfter,
            null,
            null,
            null,
            null,
            null,
            "Completed",
            null);

        repository.Add(item);

        TransactionItemRecord stored = Assert.Single(repository.List(transactionId));
        Assert.Equal(item.Id, stored.Id);
        Assert.Equal("File", stored.ItemKind);
        Assert.Equal("C:\\source.txt", stored.OriginalPath);
        Assert.Equal("C:\\destination.txt", stored.CurrentPath);
        Assert.Equal(15, stored.SizeAfter);
        Assert.Equal(modifiedAfter, stored.ModifiedUtcAfter);
        Assert.Equal("Completed", stored.Status);
    }

    private static string CreateDatabasePath()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        return Path.Combine(directory, StorageConstants.DatabaseFileName);
    }
}
