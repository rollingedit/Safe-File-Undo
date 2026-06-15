using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class SqlitePayloadRepositoryTests
{
    [Fact]
    public void Upsert_ThenGet_RoundTripsPayload()
    {
        (SqliteTransactionRepository transactions, SqlitePayloadRepository payloads) = CreateRepositories();
        Guid transactionId = CreateTransaction(transactions);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var payload = new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\payload", 42, now, now.AddDays(30), false, "Active");

        payloads.Upsert(payload);

        PayloadRecord? stored = payloads.Get(payload.Id);
        Assert.NotNull(stored);
        Assert.Equal(payload.Id, stored.Id);
        Assert.Equal(42, stored.Bytes);
        Assert.Equal("Active", stored.Status);
    }

    [Fact]
    public void ListPurgeCandidates_ExcludesPinnedPayloads()
    {
        (SqliteTransactionRepository transactions, SqlitePayloadRepository payloads) = CreateRepositories();
        Guid transactionId = CreateTransaction(transactions);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\expired", 1, now.AddDays(-40), now.AddDays(-10), false, "Active"));
        payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\pinned", 1, now.AddDays(-40), now.AddDays(-10), true, "Active"));

        IReadOnlyList<PayloadRecord> candidates = payloads.ListPurgeCandidates(now);

        Assert.Single(candidates);
        Assert.Equal(@"C:\expired", candidates[0].Path);
    }

    [Fact]
    public void ListByStatuses_ReturnsMatchingPayloadsOnly()
    {
        (SqliteTransactionRepository transactions, SqlitePayloadRepository payloads) = CreateRepositories();
        Guid transactionId = CreateTransaction(transactions);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\expired", 1, now, now.AddDays(-1), false, "Expired"));
        payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\purging", 1, now, now.AddDays(-1), false, "Purging"));
        payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\active", 1, now, now.AddDays(1), false, "Active"));

        IReadOnlyList<PayloadRecord> matches = payloads.ListByStatuses(new HashSet<string> { "Expired", "Purging" });

        Assert.Equal(2, matches.Count);
        Assert.Contains(matches, payload => payload.Path == @"C:\expired");
        Assert.Contains(matches, payload => payload.Path == @"C:\purging");
    }

    [Fact]
    public void ListUnpinnedActiveByCreated_ReturnsOldestActivePayloadsOnly()
    {
        (SqliteTransactionRepository transactions, SqlitePayloadRepository payloads) = CreateRepositories();
        Guid transactionId = CreateTransaction(transactions);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\new-active", 1, now.AddMinutes(-1), now.AddDays(30), false, "Active"));
        payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\old-active", 1, now.AddMinutes(-10), now.AddDays(30), false, "Active"));
        payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\pinned", 1, now.AddMinutes(-20), now.AddDays(30), true, "Active"));
        payloads.Upsert(new PayloadRecord(Guid.NewGuid(), transactionId, @"C:\expired", 1, now.AddMinutes(-30), now.AddDays(-1), false, "Expired"));

        IReadOnlyList<PayloadRecord> matches = payloads.ListUnpinnedActiveByCreated();

        Assert.Equal(2, matches.Count);
        Assert.Equal(@"C:\old-active", matches[0].Path);
        Assert.Equal(@"C:\new-active", matches[1].Path);
    }

    [Fact]
    public void UpdateExpiration_ChangesPayloadExpiry()
    {
        (SqliteTransactionRepository transactions, SqlitePayloadRepository payloads) = CreateRepositories();
        Guid transactionId = CreateTransaction(transactions);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid payloadId = Guid.NewGuid();
        payloads.Upsert(new PayloadRecord(payloadId, transactionId, @"C:\payload", 1, now, now.AddDays(30), false, "Active"));

        payloads.UpdateExpiration(payloadId, now.AddMinutes(10));

        PayloadRecord? updated = payloads.Get(payloadId);
        Assert.NotNull(updated);
        Assert.Equal(now.AddMinutes(10).ToString("O"), updated.ExpiresAtUtc?.ToString("O"));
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

    private static (SqliteTransactionRepository Transactions, SqlitePayloadRepository Payloads) CreateRepositories()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(directory, StorageConstants.DatabaseFileName));
        database.Migrate();
        return (new SqliteTransactionRepository(database), new SqlitePayloadRepository(database));
    }
}
