using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class RetentionManagerTests
{
    [Fact]
    public void ExpireDuePayloads_MarksPayloadExpiredAndTransactionUndoExpired()
    {
        Repositories repositories = CreateRepositories();
        Guid transactionId = CreateTransaction(repositories.Transactions);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid payloadId = Guid.NewGuid();
        repositories.Payloads.Upsert(new PayloadRecord(payloadId, transactionId, @"C:\expired", 100, now.AddDays(-40), now.AddDays(-1), false, "Active"));
        var retention = new RetentionManager(repositories.Payloads, repositories.Transactions);

        IReadOnlyList<Guid> expired = retention.ExpireDuePayloads(now);

        Assert.Equal(payloadId, Assert.Single(expired));
        Assert.Equal("Expired", repositories.Payloads.Get(payloadId)?.Status);
        TransactionRecord? transaction = repositories.Transactions.Get(transactionId);
        Assert.NotNull(transaction);
        Assert.Equal(TransactionStatus.Expired, transaction.Status);
        Assert.Equal(UndoStatus.Expired, transaction.UndoStatus);
    }

    [Fact]
    public void ExpireDuePayloads_KeepsTransactionMetadataInHistory()
    {
        Repositories repositories = CreateRepositories();
        Guid transactionId = CreateTransaction(repositories.Transactions);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        repositories.Payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\expired", 100, now.AddDays(-40), now.AddDays(-1), false, "Active"));
        var retention = new RetentionManager(repositories.Payloads, repositories.Transactions);

        retention.ExpireDuePayloads(now);

        TransactionRecord historyItem = Assert.Single(repositories.Transactions.ListRecent(10));
        Assert.Equal(transactionId, historyItem.Id);
        Assert.Equal(OperationType.Delete, historyItem.OperationType);
        Assert.Equal(TransactionStatus.Expired, historyItem.Status);
        Assert.Equal(UndoStatus.Expired, historyItem.UndoStatus);
        Assert.Equal("""{"text":"Delete 1 item"}""", historyItem.Summary);
    }

    [Fact]
    public void IsWithinQuota_UsesUnpinnedActivePayloadBytes()
    {
        Repositories repositories = CreateRepositories();
        Guid transactionId = CreateTransaction(repositories.Transactions);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        repositories.Payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\active", 90, now, now.AddDays(30), false, "Active"));
        repositories.Payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\pinned", 900, now, now.AddDays(30), true, "Active"));
        var retention = new RetentionManager(repositories.Payloads, repositories.Transactions);

        Assert.True(retention.IsWithinQuota(10, new RetentionSettings(TimeSpan.FromDays(30), 100)));
        Assert.False(retention.IsWithinQuota(11, new RetentionSettings(TimeSpan.FromDays(30), 100)));
    }

    private static Guid CreateTransaction(SqliteTransactionRepository repository)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid transactionId = Guid.NewGuid();
        repository.Upsert(new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.Delete,
            TransactionStatus.Completed,
            UndoStatus.Available,
            """{"text":"Delete 1 item"}"""));
        return transactionId;
    }

    private static Repositories CreateRepositories()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(directory, StorageConstants.DatabaseFileName));
        database.Migrate();
        return new Repositories(
            new SqliteTransactionRepository(database),
            new SqlitePayloadRepository(database));
    }

    private sealed record Repositories(SqliteTransactionRepository Transactions, SqlitePayloadRepository Payloads);
}
