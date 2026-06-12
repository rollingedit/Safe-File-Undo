using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class SqliteTransactionRepositoryTests
{
    [Fact]
    public void Upsert_ThenGet_RoundTripsTransaction()
    {
        SqliteTransactionRepository repository = CreateRepository();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var transaction = new TransactionRecord(
            Guid.NewGuid(),
            now,
            now,
            OperationType.Delete,
            TransactionStatus.Planned,
            UndoStatus.UnavailableUnsupported,
            """{"text":"Delete 1 item"}""");

        repository.Upsert(transaction);

        TransactionRecord? stored = repository.Get(transaction.Id);
        Assert.NotNull(stored);
        Assert.Equal(transaction.Id, stored.Id);
        Assert.Equal(OperationType.Delete, stored.OperationType);
        Assert.Equal(TransactionStatus.Planned, stored.Status);
    }

    [Fact]
    public void UpdateUndoStatus_MarksTransactionExpired()
    {
        SqliteTransactionRepository repository = CreateRepository();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var transaction = new TransactionRecord(
            Guid.NewGuid(),
            now,
            now,
            OperationType.Delete,
            TransactionStatus.Completed,
            UndoStatus.Available,
            """{"text":"Delete 1 item"}""");

        repository.Upsert(transaction);
        repository.UpdateUndoStatus(transaction.Id, TransactionStatus.Expired, UndoStatus.Expired, now.AddDays(31));

        TransactionRecord? stored = repository.Get(transaction.Id);
        Assert.NotNull(stored);
        Assert.Equal(TransactionStatus.Expired, stored.Status);
        Assert.Equal(UndoStatus.Expired, stored.UndoStatus);
    }

    private static SqliteTransactionRepository CreateRepository()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(directory, StorageConstants.DatabaseFileName));
        database.Migrate();
        return new SqliteTransactionRepository(database);
    }
}
