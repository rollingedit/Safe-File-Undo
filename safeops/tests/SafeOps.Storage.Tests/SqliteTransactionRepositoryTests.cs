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

    [Fact]
    public void ListByStatuses_ReturnsOnlyMatchingTransactions()
    {
        SqliteTransactionRepository repository = CreateRepository();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var executing = new TransactionRecord(Guid.NewGuid(), now, now, OperationType.Move, TransactionStatus.Executing, UndoStatus.UnavailableUnsupported, """{"text":"Move"}""");
        var completed = new TransactionRecord(Guid.NewGuid(), now, now, OperationType.Move, TransactionStatus.Completed, UndoStatus.Available, """{"text":"Move"}""");
        repository.Upsert(executing);
        repository.Upsert(completed);

        IReadOnlyList<TransactionRecord> matches = repository.ListByStatuses(new HashSet<TransactionStatus> { TransactionStatus.Executing });

        Assert.Single(matches);
        Assert.Equal(executing.Id, matches[0].Id);
    }

    [Fact]
    public void SetPinned_ThenIsPinned_RoundTripsPinnedState()
    {
        SqliteTransactionRepository repository = CreateRepository();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var transaction = new TransactionRecord(Guid.NewGuid(), now, now, OperationType.Delete, TransactionStatus.Completed, UndoStatus.Available, """{"text":"Delete"}""");
        repository.Upsert(transaction);

        repository.SetPinned(transaction.Id, true);
        Assert.True(repository.IsPinned(transaction.Id));

        repository.SetPinned(transaction.Id, false);
        Assert.False(repository.IsPinned(transaction.Id));
    }

    [Fact]
    public void ListRecent_ReturnsNewestTransactionsFirst()
    {
        SqliteTransactionRepository repository = CreateRepository();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var older = new TransactionRecord(Guid.NewGuid(), now.AddMinutes(-2), now.AddMinutes(-2), OperationType.Delete, TransactionStatus.Completed, UndoStatus.Available, """{"text":"Old"}""");
        var newer = new TransactionRecord(Guid.NewGuid(), now, now, OperationType.Move, TransactionStatus.Completed, UndoStatus.Available, """{"text":"New"}""");
        repository.Upsert(older);
        repository.Upsert(newer);

        IReadOnlyList<TransactionRecord> recent = repository.ListRecent(10);

        Assert.Equal(newer.Id, recent[0].Id);
        Assert.Equal(older.Id, recent[1].Id);
    }

    [Fact]
    public void ListRecent_RespectsLimit()
    {
        SqliteTransactionRepository repository = CreateRepository();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        repository.Upsert(new TransactionRecord(Guid.NewGuid(), now.AddMinutes(-2), now.AddMinutes(-2), OperationType.Delete, TransactionStatus.Completed, UndoStatus.Available, """{"text":"One"}"""));
        repository.Upsert(new TransactionRecord(Guid.NewGuid(), now, now, OperationType.Move, TransactionStatus.Completed, UndoStatus.Available, """{"text":"Two"}"""));

        Assert.Single(repository.ListRecent(1));
    }

    private static SqliteTransactionRepository CreateRepository()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(directory, StorageConstants.DatabaseFileName));
        database.Migrate();
        return new SqliteTransactionRepository(database);
    }
}
