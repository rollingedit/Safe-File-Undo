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
    public void PurgeExpiredPayloadFiles_RemovesFilesAndMarksPayloadPurged()
    {
        Repositories repositories = CreateRepositories();
        Guid transactionId = CreateTransaction(repositories.Transactions);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string payloadPath = Path.Combine(repositories.Root, "payload.txt");
        File.WriteAllText(payloadPath, "expired payload");
        Guid payloadId = Guid.NewGuid();
        repositories.Payloads.Upsert(new PayloadRecord(payloadId, transactionId, payloadPath, 15, now.AddDays(-40), now.AddDays(-1), false, "Expired"));
        var retention = new RetentionManager(repositories.Payloads, repositories.Transactions);

        IReadOnlyList<Guid> purged = retention.PurgeExpiredPayloadFiles();

        Assert.Equal(payloadId, Assert.Single(purged));
        Assert.False(File.Exists(payloadPath));
        Assert.Equal("Purged", repositories.Payloads.Get(payloadId)?.Status);
    }

    [Fact]
    public void PurgeExpiredPayloadFiles_ResumesPurgingPayloadAfterInterruption()
    {
        Repositories repositories = CreateRepositories();
        Guid transactionId = CreateTransaction(repositories.Transactions);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string payloadDirectory = Path.Combine(repositories.Root, "payload-directory");
        Directory.CreateDirectory(payloadDirectory);
        File.WriteAllText(Path.Combine(payloadDirectory, "payload.txt"), "expired payload");
        Guid payloadId = Guid.NewGuid();
        repositories.Payloads.Upsert(new PayloadRecord(payloadId, transactionId, payloadDirectory, 15, now.AddDays(-40), now.AddDays(-1), false, "Purging"));
        var retention = new RetentionManager(repositories.Payloads, repositories.Transactions);

        IReadOnlyList<Guid> purged = retention.PurgeExpiredPayloadFiles();

        Assert.Equal(payloadId, Assert.Single(purged));
        Assert.False(Directory.Exists(payloadDirectory));
        Assert.Equal("Purged", repositories.Payloads.Get(payloadId)?.Status);
    }

    [Fact]
    public void PurgeExpiredPayloadFiles_CompletesPurgingStatusWhenPayloadPathAlreadyGone()
    {
        Repositories repositories = CreateRepositories();
        Guid transactionId = CreateTransaction(repositories.Transactions);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string payloadPath = Path.Combine(repositories.Root, "missing-payload.txt");
        Guid payloadId = Guid.NewGuid();
        repositories.Payloads.Upsert(new PayloadRecord(payloadId, transactionId, payloadPath, 15, now.AddDays(-40), now.AddDays(-1), false, "Purging"));
        var retention = new RetentionManager(repositories.Payloads, repositories.Transactions);

        IReadOnlyList<Guid> purged = retention.PurgeExpiredPayloadFiles();

        Assert.Equal(payloadId, Assert.Single(purged));
        Assert.Equal("Purged", repositories.Payloads.Get(payloadId)?.Status);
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

    [Fact]
    public void EnforcePayloadQuota_ExpiresOldestInactivePayloadsFirst()
    {
        Repositories repositories = CreateRepositories();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid oldTransactionId = CreateTransaction(repositories.Transactions, now.AddMinutes(-30));
        Guid activeTransactionId = CreateTransaction(repositories.Transactions, now);
        Guid oldPayloadId = Guid.NewGuid();
        Guid activePayloadId = Guid.NewGuid();
        repositories.Payloads.Upsert(new PayloadRecord(oldPayloadId, oldTransactionId, @"C:\old", 80, now.AddMinutes(-30), now.AddDays(30), false, "Active"));
        repositories.Payloads.Upsert(new PayloadRecord(activePayloadId, activeTransactionId, @"C:\active", 80, now, now.AddDays(30), false, "Active"));
        var retention = new RetentionManager(repositories.Payloads, repositories.Transactions);

        IReadOnlyList<Guid> expired = retention.EnforcePayloadQuota(
            new RetentionSettings(TimeSpan.FromDays(30), 100),
            new HashSet<Guid> { activeTransactionId },
            now);

        Assert.Equal(oldPayloadId, Assert.Single(expired));
        Assert.Equal("Expired", repositories.Payloads.Get(oldPayloadId)?.Status);
        Assert.Equal("Active", repositories.Payloads.Get(activePayloadId)?.Status);
        Assert.Equal(UndoStatus.Expired, repositories.Transactions.Get(oldTransactionId)?.UndoStatus);
        Assert.Equal(UndoStatus.Available, repositories.Transactions.Get(activeTransactionId)?.UndoStatus);
    }

    [Fact]
    public void EnforcePayloadQuota_DoesNotPurgeProtectedActiveWindow()
    {
        Repositories repositories = CreateRepositories();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid activeTransactionId = CreateTransaction(repositories.Transactions, now);
        Guid activePayloadId = Guid.NewGuid();
        repositories.Payloads.Upsert(new PayloadRecord(activePayloadId, activeTransactionId, @"C:\active", 200, now, now.AddDays(30), false, "Active"));
        var retention = new RetentionManager(repositories.Payloads, repositories.Transactions);

        IReadOnlyList<Guid> expired = retention.EnforcePayloadQuota(
            new RetentionSettings(TimeSpan.FromDays(30), 100),
            new HashSet<Guid> { activeTransactionId },
            now);

        Assert.Empty(expired);
        Assert.Equal("Active", repositories.Payloads.Get(activePayloadId)?.Status);
        Assert.Equal(UndoStatus.Available, repositories.Transactions.Get(activeTransactionId)?.UndoStatus);
    }

    [Fact]
    public void ArmInactivePayloadGrace_ShortensInactivePayloadExpiry()
    {
        Repositories repositories = CreateRepositories();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid inactiveTransactionId = CreateTransaction(repositories.Transactions, now.AddMinutes(-30));
        Guid activeTransactionId = CreateTransaction(repositories.Transactions, now);
        Guid inactivePayloadId = Guid.NewGuid();
        Guid activePayloadId = Guid.NewGuid();
        repositories.Payloads.Upsert(new PayloadRecord(inactivePayloadId, inactiveTransactionId, @"C:\inactive", 80, now.AddMinutes(-30), now.AddDays(30), false, "Active"));
        repositories.Payloads.Upsert(new PayloadRecord(activePayloadId, activeTransactionId, @"C:\active", 80, now, now.AddDays(30), false, "Active"));
        var retention = new RetentionManager(repositories.Payloads, repositories.Transactions);

        IReadOnlyList<Guid> armed = retention.ArmInactivePayloadGrace(
            TimeSpan.FromMinutes(10),
            new HashSet<Guid> { activeTransactionId },
            now);

        Assert.Equal(inactivePayloadId, Assert.Single(armed));
        Assert.Equal(now.AddMinutes(10).ToString("O"), repositories.Payloads.Get(inactivePayloadId)?.ExpiresAtUtc?.ToString("O"));
        Assert.Equal(now.AddDays(30).ToString("O"), repositories.Payloads.Get(activePayloadId)?.ExpiresAtUtc?.ToString("O"));
    }

    [Fact]
    public void ArmInactivePayloadGrace_DoesNotExtendShorterExpiry()
    {
        Repositories repositories = CreateRepositories();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid transactionId = CreateTransaction(repositories.Transactions, now.AddMinutes(-30));
        Guid payloadId = Guid.NewGuid();
        repositories.Payloads.Upsert(new PayloadRecord(payloadId, transactionId, @"C:\inactive", 80, now.AddMinutes(-30), now.AddMinutes(2), false, "Active"));
        var retention = new RetentionManager(repositories.Payloads, repositories.Transactions);

        IReadOnlyList<Guid> armed = retention.ArmInactivePayloadGrace(TimeSpan.FromMinutes(10), new HashSet<Guid>(), now);

        Assert.Empty(armed);
        Assert.Equal(now.AddMinutes(2).ToString("O"), repositories.Payloads.Get(payloadId)?.ExpiresAtUtc?.ToString("O"));
    }

    private static Guid CreateTransaction(SqliteTransactionRepository repository)
    {
        return CreateTransaction(repository, DateTimeOffset.UtcNow);
    }

    private static Guid CreateTransaction(SqliteTransactionRepository repository, DateTimeOffset now)
    {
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
            directory,
            new SqliteTransactionRepository(database),
            new SqlitePayloadRepository(database));
    }

    private sealed record Repositories(string Root, SqliteTransactionRepository Transactions, SqlitePayloadRepository Payloads);
}
