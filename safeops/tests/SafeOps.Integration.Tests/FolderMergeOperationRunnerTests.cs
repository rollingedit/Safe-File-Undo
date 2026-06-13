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
        Assert.Contains(steps.List(result.Transaction.Id), step => step.StepType == "UndoFolderMerge" && step.Status == "Completed");
        Assert.Contains(steps.List(result.Transaction.Id), step => step.StepType == "UndoFolderMerge:CopyFile" && step.Status == "Completed");
        Assert.Contains(steps.List(result.Transaction.Id), step => step.StepType == "UndoFolderMerge:OverwriteFile" && step.Status == "Completed");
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
        Assert.Contains(steps.List(result.Transaction.Id), step => step.StepType == "UndoFolderMerge:CopyFile" && step.Status == "Failed");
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
        Assert.Contains(steps.List(result.Transaction.Id), step => step.StepType == "UndoFolderMerge:OverwriteFile" && step.Status == "Failed");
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

    [Fact]
    public void Recovery_WhenFolderMergeHasPendingSteps_ResumesAndCompletesUndoableTransaction()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        CreateMergeFixture(source, destination);
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, FolderMergeOperationRunner runner) = CreateRunner(root);
        Guid transactionId = Guid.NewGuid();
        string payloadPath = Path.Combine(root, "payload-root", "overwrite.payload");
        Directory.CreateDirectory(Path.GetDirectoryName(payloadPath)!);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        transactions.Upsert(new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.FolderMerge,
            TransactionStatus.Executing,
            UndoStatus.UnavailableUnsupported,
            """{"text":"Folder merge recovery"}"""));
        AddFolderMergeRoot(items, transactionId, source, destination);
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), transactionId, 1, "FolderMerge:CreateDirectory", "Pending", Path.Combine(source, "nested"), Path.Combine(destination, "nested"), null));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), transactionId, 2, "FolderMerge:CopyFile", "Pending", Path.Combine(source, "nested", "new.txt"), Path.Combine(destination, "nested", "new.txt"), null));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), transactionId, 3, "FolderMerge:OverwriteFile", "Pending", Path.Combine(source, "overwrite.txt"), Path.Combine(destination, "overwrite.txt"), payloadPath));

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Completed, recovered.Status);
        Assert.Equal(UndoStatus.Available, recovered.UndoStatus);
        Assert.All(steps.List(transactionId), step => Assert.Equal("Completed", step.Status));
        Assert.Equal("new nested", File.ReadAllText(Path.Combine(destination, "nested", "new.txt")));
        Assert.Equal("new overwrite", File.ReadAllText(Path.Combine(destination, "overwrite.txt")));
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(transactionId));
        Assert.Equal("Active", payload.Status);
        Assert.Equal("old overwrite", File.ReadAllText(payload.Path));

        TransactionRecord undone = runner.Undo(ReconstructFolderMergePlanForTest(transactionId, source, destination, items));

        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.False(File.Exists(Path.Combine(destination, "nested", "new.txt")));
        Assert.False(Directory.Exists(Path.Combine(destination, "nested")));
        Assert.Equal("old overwrite", File.ReadAllText(Path.Combine(destination, "overwrite.txt")));
    }

    [Fact]
    public void Recovery_WhenFolderMergeOverwriteStartedAndFinished_CompletesPayloadMetadata()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        string sourceOverwrite = Path.Combine(source, "overwrite.txt");
        string destinationOverwrite = Path.Combine(destination, "overwrite.txt");
        File.WriteAllText(sourceOverwrite, "new overwrite");
        File.WriteAllText(destinationOverwrite, "old overwrite");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, FolderMergeOperationRunner runner) = CreateRunner(root);
        Guid transactionId = Guid.NewGuid();
        string payloadPath = Path.Combine(root, "payload-root", "overwrite-started.payload");
        Directory.CreateDirectory(Path.GetDirectoryName(payloadPath)!);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        transactions.Upsert(new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.FolderMerge,
            TransactionStatus.Executing,
            UndoStatus.UnavailableUnsupported,
            """{"text":"Folder merge started recovery"}"""));
        AddFolderMergeRoot(items, transactionId, source, destination);
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), transactionId, 1, "FolderMerge:OverwriteFile", "Started", sourceOverwrite, destinationOverwrite, payloadPath));
        File.Move(destinationOverwrite, payloadPath);
        File.Copy(sourceOverwrite, destinationOverwrite);

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Completed, recovered.Status);
        Assert.Equal(UndoStatus.Available, recovered.UndoStatus);
        Assert.Equal("Completed", Assert.Single(steps.List(transactionId)).Status);
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(transactionId));
        Assert.Equal("Active", payload.Status);
        Assert.Equal("old overwrite", File.ReadAllText(payload.Path));

        TransactionRecord undone = runner.Undo(ReconstructFolderMergePlanForTest(transactionId, source, destination, items));

        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.Equal("old overwrite", File.ReadAllText(destinationOverwrite));
    }

    [Fact]
    public void Recovery_WhenFolderMergeUndoHasPendingItemSteps_ResumesAndCompletesUndo()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        CreateMergeFixture(source, destination);
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, FolderMergeOperationRunner runner) = CreateRunner(root);
        FolderMergeOperationResult result = runner.Run(source, destination);
        TransactionRecord undoPlanning = TransactionStateMachine.Transition(result.Transaction, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
        transactions.Upsert(undoPlanning);
        TransactionRecord undoing = TransactionStateMachine.Transition(undoPlanning, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
        transactions.Upsert(undoing);
        int order = steps.List(result.Transaction.Id).Count + 1;
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), result.Transaction.Id, order++, "UndoFolderMerge", "Started", destination, source, null));
        foreach (TransactionItemRecord item in items.List(result.Transaction.Id)
                     .Where(item => item.ItemKind.StartsWith("FolderMerge:", StringComparison.Ordinal))
                     .Reverse())
        {
            steps.Add(new TransactionStepRecord(
                Guid.NewGuid(),
                result.Transaction.Id,
                order++,
                $"Undo{item.ItemKind}",
                "Pending",
                item.CurrentPath,
                item.OriginalPath,
                item.PayloadPath));
        }

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Undone, recovered.Status);
        Assert.Equal(UndoStatus.Undone, recovered.UndoStatus);
        Assert.False(File.Exists(Path.Combine(destination, "nested", "new.txt")));
        Assert.False(Directory.Exists(Path.Combine(destination, "nested")));
        Assert.Equal("old overwrite", File.ReadAllText(Path.Combine(destination, "overwrite.txt")));
        Assert.Equal("Restored", Assert.Single(payloads.ListByTransaction(result.Transaction.Id)).Status);
        Assert.All(steps.List(result.Transaction.Id).Where(step => step.StepType.StartsWith("UndoFolderMerge", StringComparison.Ordinal)), step => Assert.Equal("Completed", step.Status));
    }

    [Fact]
    public void Recovery_WhenFolderMergeOverwriteUndoFinishedBeforeStepCommit_CompletesUndo()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        CreateMergeFixture(source, destination);
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, FolderMergeOperationRunner runner) = CreateRunner(root);
        FolderMergeOperationResult result = runner.Run(source, destination);
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        string copied = Path.Combine(destination, "nested", "new.txt");
        string createdDirectory = Path.Combine(destination, "nested");
        string overwritten = Path.Combine(destination, "overwrite.txt");
        TransactionRecord undoPlanning = TransactionStateMachine.Transition(result.Transaction, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
        transactions.Upsert(undoPlanning);
        TransactionRecord undoing = TransactionStateMachine.Transition(undoPlanning, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
        transactions.Upsert(undoing);
        int order = steps.List(result.Transaction.Id).Count + 1;
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), result.Transaction.Id, order++, "UndoFolderMerge", "Started", destination, source, null));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), result.Transaction.Id, order++, "UndoFolderMerge:OverwriteFile", "Started", overwritten, Path.Combine(source, "overwrite.txt"), payload.Path));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), result.Transaction.Id, order++, "UndoFolderMerge:CopyFile", "Pending", copied, Path.Combine(source, "nested", "new.txt"), null));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), result.Transaction.Id, order, "UndoFolderMerge:CreateDirectory", "Pending", createdDirectory, Path.Combine(source, "nested"), null));
        File.Delete(overwritten);
        File.Move(payload.Path, overwritten);

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Undone, recovered.Status);
        Assert.Equal(UndoStatus.Undone, recovered.UndoStatus);
        Assert.Equal("old overwrite", File.ReadAllText(overwritten));
        Assert.False(File.Exists(copied));
        Assert.False(Directory.Exists(createdDirectory));
        Assert.Equal("Restored", Assert.Single(payloads.ListByTransaction(result.Transaction.Id)).Status);
        Assert.All(steps.List(result.Transaction.Id).Where(step => step.StepType.StartsWith("UndoFolderMerge", StringComparison.Ordinal)), step => Assert.Equal("Completed", step.Status));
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

    private static void AddFolderMergeRoot(SqliteTransactionItemRepository items, Guid transactionId, string source, string destination)
    {
        items.Add(new TransactionItemRecord(
            Guid.NewGuid(),
            transactionId,
            "FolderMergeRoot",
            source,
            destination,
            source,
            destination,
            null,
            true,
            true,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            "Completed",
            null));
    }

    private static FolderMergeOperationPlan ReconstructFolderMergePlanForTest(
        Guid transactionId,
        string source,
        string destination,
        SqliteTransactionItemRepository items)
    {
        var operationItems = new List<FolderMergeOperationItem>();
        foreach (TransactionItemRecord item in items.List(transactionId).Where(item => item.ItemKind.StartsWith("FolderMerge:", StringComparison.Ordinal)))
        {
            string actionName = item.ItemKind["FolderMerge:".Length..];
            FolderMergeAction action = Enum.Parse<FolderMergeAction>(actionName);
            FileSnapshot? snapshot = action is FolderMergeAction.CopyFile or FolderMergeAction.OverwriteFile
                ? new FileSnapshot(item.SizeAfter!.Value, item.ModifiedUtcAfter!.Value.UtcDateTime)
                : null;
            operationItems.Add(new FolderMergeOperationItem(
                new FolderMergeItem(action, item.OriginalPath!, item.CurrentPath!, item.Reason),
                item.PayloadPath,
                snapshot));
        }

        return new FolderMergeOperationPlan(transactionId, source, destination, operationItems);
    }
}
