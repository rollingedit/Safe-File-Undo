using SafeOps.Storage;

namespace SafeOps.Recovery.Tests;

internal sealed class RecoveryTestStore
{
    private RecoveryTestStore(
        string root,
        SafeOpsDatabase database,
        SqliteTransactionRepository transactions,
        SqliteHealthEventRepository healthEvents)
    {
        Root = root;
        Database = database;
        Transactions = transactions;
        HealthEvents = healthEvents;
    }

    public string Root { get; }

    public SafeOpsDatabase Database { get; }

    public SqliteTransactionRepository Transactions { get; }

    public SqliteHealthEventRepository HealthEvents { get; }

    public static RecoveryTestStore Create()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Recovery.Tests", Guid.NewGuid().ToString("N"));
        var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
        database.Migrate();
        return new RecoveryTestStore(
            root,
            database,
            new SqliteTransactionRepository(database),
            new SqliteHealthEventRepository(database));
    }
}
