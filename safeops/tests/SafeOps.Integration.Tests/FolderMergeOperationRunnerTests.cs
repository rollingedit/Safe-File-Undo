using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Operations;
using SafeOps.Storage;

namespace SafeOps.Integration.Tests;

public sealed class FolderMergeOperationRunnerTests
{
    [Fact]
    public void Run_CreatesCopiesOverwritesAndPersistsPayloads()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        CreateMergeFixture(source, destination);
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, FolderMergeOperationRunner runner) = CreateRunner(root);

        FolderMergeOperationResult result = runner.Run(source, destination);

        Assert.Equal("new nested", File.ReadAllText(Path.Combine(destination, "nested", "new.txt")));
        Assert.Equal("new overwrite", File.ReadAllText(Path.Combine(destination, "overwrite.txt")));
        Assert.Equal("same", File.ReadAllText(Path.Combine(destination, "same.txt")));
        Assert.Equal(TransactionStatus.Completed, transactions.Get(result.Transaction.Id)?.Status);
        Assert.Equal(UndoStatus.Available, transactions.Get(result.Transaction.Id)?.UndoStatus);

        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal(3, storedSteps.Count);
        Assert.Contains(storedSteps, step => step.StepType == "FolderMerge:CreateDirectory" && step.Status == "Completed");
        Assert.Contains(storedSteps, step => step.StepType == "FolderMerge:CopyFile" && step.Status == "Completed");
        Assert.Contains(storedSteps, step => step.StepType == "FolderMerge:OverwriteFile" && step.Status == "Completed");

        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        Assert.Equal("Active", payload.Status);
        Assert.Equal("old overwrite", File.ReadAllText(payload.Path));
        IReadOnlyList<TransactionItemRecord> itemRecords = items.List(result.Transaction.Id);
        Assert.Contains(itemRecords, item => item.ItemKind == "FolderMergeRoot" && item.OriginalPath == source && item.CurrentPath == destination);
        Assert.Contains(itemRecords, item => item.ItemKind == "FolderMerge:CreateDirectory");
        Assert.Contains(itemRecords, item => item.ItemKind == "FolderMerge:CopyFile" && item.SizeAfter is not null && item.ModifiedUtcAfter is not null);
        Assert.Contains(itemRecords, item => item.ItemKind == "FolderMerge:OverwriteFile" && item.PayloadPath == payload.Path && item.SizeAfter is not null && item.ModifiedUtcAfter is not null);
    }

    [Fact]
    public void Undo_ReversesCreatedAndOverwrittenItems()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        CreateMergeFixture(source, destination);
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, _, FolderMergeOperationRunner runner) = CreateRunner(root);
        FolderMergeOperationResult result = runner.Run(source, destination);

        TransactionRecord undone = runner.Undo(result.Plan);

        Assert.False(File.Exists(Path.Combine(destination, "nested", "new.txt")));
        Assert.False(Directory.Exists(Path.Combine(destination, "nested")));
        Assert.Equal("old overwrite", File.ReadAllText(Path.Combine(destination, "overwrite.txt")));
        Assert.Equal("same", File.ReadAllText(Path.Combine(destination, "same.txt")));
        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.Equal(UndoStatus.Undone, undone.UndoStatus);
        Assert.Equal("Restored", Assert.Single(payloads.ListByTransaction(result.Transaction.Id)).Status);
        Assert.Equal("UndoFolderMerge", steps.List(result.Transaction.Id).Last().StepType);
        Assert.Equal(TransactionStatus.Undone, transactions.Get(result.Transaction.Id)?.Status);
    }

    [Fact]
    public void Run_WithUnsupportedPlan_MarksNonReversibleAndDoesNotModifyDestination()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(Path.Combine(destination, "conflict.txt"));
        File.WriteAllText(Path.Combine(source, "conflict.txt"), "source file");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, _, FolderMergeOperationRunner runner) = CreateRunner(root);

        Assert.Throws<NotSupportedException>(() => runner.Run(source, destination));

        TransactionRecord stored = Assert.Single(transactions.ListRecent(10));
        Assert.Equal(TransactionStatus.NonReversible, stored.Status);
        Assert.Equal(UndoStatus.NonReversible, stored.UndoStatus);
        Assert.True(Directory.Exists(Path.Combine(destination, "conflict.txt")));
        Assert.Empty(steps.List(stored.Id));
        Assert.Empty(payloads.ListByTransaction(stored.Id));
    }

    [Fact]
    public void Undo_WhenCopiedFileChangedAfterMerge_MarksFailedAndPreservesChangedFile()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        CreateMergeFixture(source, destination);
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository _, _, FolderMergeOperationRunner runner) = CreateRunner(root);
        FolderMergeOperationResult result = runner.Run(source, destination);
        string copied = Path.Combine(destination, "nested", "new.txt");
        File.WriteAllText(copied, "user changed copied file");

        Assert.Throws<IOException>(() => runner.Undo(result.Plan));

        Assert.Equal("user changed copied file", File.ReadAllText(copied));
        TransactionRecord stored = transactions.Get(result.Transaction.Id)!;
        Assert.Equal(TransactionStatus.Failed, stored.Status);
        Assert.Equal(UndoStatus.Available, stored.UndoStatus);
        Assert.Equal("Failed", steps.List(result.Transaction.Id).Last().Status);
    }

    [Fact]
    public void Undo_WhenOverwrittenFileChangedAfterMerge_MarksFailedAndPreservesChangedFile()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        CreateMergeFixture(source, destination);
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, _, FolderMergeOperationRunner runner) = CreateRunner(root);
        FolderMergeOperationResult result = runner.Run(source, destination);
        string overwritten = Path.Combine(destination, "overwrite.txt");
        File.WriteAllText(overwritten, "user changed overwritten file");

        Assert.Throws<IOException>(() => runner.Undo(result.Plan));

        Assert.Equal("user changed overwritten file", File.ReadAllText(overwritten));
        Assert.Equal("Active", Assert.Single(payloads.ListByTransaction(result.Transaction.Id)).Status);
        TransactionRecord stored = transactions.Get(result.Transaction.Id)!;
        Assert.Equal(TransactionStatus.Failed, stored.Status);
        Assert.Equal(UndoStatus.Available, stored.UndoStatus);
        Assert.Equal("Failed", steps.List(result.Transaction.Id).Last().Status);
    }

    [Fact]
    public void Undo_WhenPreservedMergePayloadExpired_BlocksBeforeChangingFiles()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        CreateMergeFixture(source, destination);
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, _, FolderMergeOperationRunner runner) = CreateRunner(root);
        FolderMergeOperationResult result = runner.Run(source, destination);
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        payloads.UpdateStatus(payload.Id, "Expired");
        transactions.UpdateUndoStatus(result.Transaction.Id, TransactionStatus.Expired, UndoStatus.Expired, DateTimeOffset.UtcNow);

        Assert.Throws<InvalidOperationException>(() => runner.Undo(result.Plan));

        Assert.Equal("new overwrite", File.ReadAllText(Path.Combine(destination, "overwrite.txt")));
        Assert.True(File.Exists(Path.Combine(destination, "nested", "new.txt")));
        Assert.True(File.Exists(payload.Path));
        Assert.Equal(3, steps.List(result.Transaction.Id).Count);
        Assert.Equal(TransactionStatus.Expired, transactions.Get(result.Transaction.Id)?.Status);
    }

    private static void CreateMergeFixture(string source, string destination)
    {
        Directory.CreateDirectory(Path.Combine(source, "nested"));
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(source, "nested", "new.txt"), "new nested");
        File.WriteAllText(Path.Combine(source, "overwrite.txt"), "new overwrite");
        File.WriteAllText(Path.Combine(destination, "overwrite.txt"), "old overwrite");
        File.WriteAllText(Path.Combine(source, "same.txt"), "same");
        File.WriteAllText(Path.Combine(destination, "same.txt"), "same");
    }

    private static (
        SqliteTransactionRepository Transactions,
        SqliteTransactionStepRepository Steps,
        SqlitePayloadRepository Payloads,
        SqliteTransactionItemRepository Items,
        FolderMergeOperationRunner Runner) CreateRunner(string root)
    {
        var database = new SafeOpsDatabase(Path.Combine(root, "safeops.db"));
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var items = new SqliteTransactionItemRepository(database);
        var runner = new FolderMergeOperationRunner(
            new FolderMergePlanner(),
            new PayloadStoreManager(Path.Combine(root, "payload-root")),
            transactions,
            steps,
            payloads,
            items);
        return (transactions, steps, payloads, items, runner);
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Integration.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
