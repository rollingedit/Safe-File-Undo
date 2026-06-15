using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Operations;
using SafeOps.Storage;

namespace SafeOps.Integration.Tests;

public sealed class SafeRenameOperationRunnerTests
{
    [Fact]
    public void Run_RenamesFileAndPersistsTransactionAndStep()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "renamed.txt");
        File.WriteAllText(source, "journaled rename");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, SafeRenameOperationRunner runner) = CreateRunner(root);

        SafeRenameOperationResult result = runner.Run(source, "renamed.txt");

        Assert.False(File.Exists(source));
        Assert.Equal("journaled rename", File.ReadAllText(destination));
        TransactionRecord? storedTransaction = transactions.Get(result.Transaction.Id);
        Assert.NotNull(storedTransaction);
        Assert.Equal(OperationType.Rename, storedTransaction.OperationType);
        Assert.Equal(TransactionStatus.Completed, storedTransaction.Status);
        Assert.Equal(UndoStatus.Available, storedTransaction.UndoStatus);

        TransactionStepRecord step = Assert.Single(steps.List(result.Transaction.Id));
        Assert.Equal("Rename", step.StepType);
        Assert.Equal("Completed", step.Status);
        Assert.Equal(source, step.FromPath);
        Assert.Equal(destination, step.ToPath);

        TransactionItemRecord item = Assert.Single(items.List(result.Transaction.Id));
        Assert.Equal("File", item.ItemKind);
        Assert.Equal(source, item.OriginalPath);
        Assert.Equal(destination, item.CurrentPath);
        Assert.Equal("Completed", item.Status);
        Assert.NotNull(item.SizeAfter);
        Assert.NotNull(item.ModifiedUtcAfter);
        Assert.Empty(payloads.ListByTransaction(result.Transaction.Id));
    }

    [Fact]
    public void Undo_RestoresOriginalNameAndPersistsUndoStep()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "renamed.txt");
        File.WriteAllText(source, "journaled rename undo");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, _, _, SafeRenameOperationRunner runner) = CreateRunner(root);
        SafeRenameOperationResult result = runner.Run(source, "renamed.txt");

        TransactionRecord undone = runner.Undo(result.Plan);

        Assert.Equal("journaled rename undo", File.ReadAllText(source));
        Assert.False(File.Exists(destination));
        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.Equal(UndoStatus.Undone, undone.UndoStatus);

        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal(2, storedSteps.Count);
        Assert.Equal("UndoRename", storedSteps[1].StepType);
        Assert.Equal("Completed", storedSteps[1].Status);
        Assert.Equal(destination, storedSteps[1].FromPath);
        Assert.Equal(source, storedSteps[1].ToPath);
        Assert.Equal(TransactionStatus.Undone, transactions.Get(result.Transaction.Id)?.Status);
    }

    [Fact]
    public void Undo_WhenOriginalNameOccupied_MarksTransactionAndStepFailed()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "journaled rename conflict");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, _, _, SafeRenameOperationRunner runner) = CreateRunner(root);
        SafeRenameOperationResult result = runner.Run(source, "renamed.txt");
        File.WriteAllText(source, "conflict");

        Assert.Throws<IOException>(() => runner.Undo(result.Plan));

        TransactionRecord stored = transactions.Get(result.Transaction.Id)!;
        Assert.Equal(TransactionStatus.Failed, stored.Status);
        Assert.Equal(UndoStatus.Available, stored.UndoStatus);
        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal("UndoRename", storedSteps[1].StepType);
        Assert.Equal("Failed", storedSteps[1].Status);
    }

    private static (
        SqliteTransactionRepository Transactions,
        SqliteTransactionStepRepository Steps,
        SqlitePayloadRepository Payloads,
        SqliteTransactionItemRepository Items,
        SafeRenameOperationRunner Runner) CreateRunner(string root)
    {
        var database = new SafeOpsDatabase(Path.Combine(root, "safeops.db"));
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var items = new SqliteTransactionItemRepository(database);
        return (transactions, steps, payloads, items, new SafeRenameOperationRunner(new SafeRenameService(), transactions, steps, items));
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Integration.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
