using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Storage.Tests;

public sealed class SqlitePayloadRepositoryTransactionTests
{
    [Fact]
    public void ListByTransaction_ReturnsOnlyPayloadsForTransaction()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(directory, StorageConstants.DatabaseFileName));
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid first = CreateTransaction(transactions, now);
        Guid second = CreateTransaction(transactions, now);
        payloads.Upsert(new PayloadRecord(Guid.NewGuid(), first, @"C:\first", 1, now, now.AddDays(30), false, "Active"));
        payloads.Upsert(new PayloadRecord(Guid.NewGuid(), second, @"C:\second", 1, now, now.AddDays(30), false, "Active"));

        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(first));

        Assert.Equal(@"C:\first", payload.Path);
    }

    private static Guid CreateTransaction(SqliteTransactionRepository transactions, DateTimeOffset now)
    {
        Guid id = Guid.NewGuid();
        transactions.Upsert(new TransactionRecord(id, now, now, OperationType.Delete, TransactionStatus.Completed, UndoStatus.Available, """{"text":"Delete"}"""));
        return id;
    }
}
