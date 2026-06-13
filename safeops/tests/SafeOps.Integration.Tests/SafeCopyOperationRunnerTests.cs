using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Operations;
using SafeOps.Storage;

namespace SafeOps.Integration.Tests;

public sealed class SafeCopyOperationRunnerTests
{
    [Fact]
    public void Run_CopiesFileAndPersistsTransactionAndStep()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "journaled copy");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, SafeCopyOperationRunner runner) = CreateRunner(root);

        SafeCopyOperationResult result = runner.Run(source, destination);

        Assert.Equal("journaled copy", File.ReadAllText(source));
        Assert.Equal("journaled copy", File.ReadAllText(destination));
        TransactionRecord? storedTransaction = transactions.Get(result.Transaction.Id);
        Assert.NotNull(storedTransaction);
        Assert.Equal(TransactionStatus.Completed, storedTransaction.Status);
        Assert.Equal(UndoStatus.Available, storedTransaction.UndoStatus);

        TransactionStepRecord step = Assert.Single(steps.List(result.Transaction.Id));
        Assert.Equal("Copy", step.StepType);
        Assert.Equal("Completed", step.Status);
        Assert.Equal(source, step.FromPath);
        Assert.Equal(destination, step.ToPath);
        Assert.Empty(payloads.ListByTransaction(result.Transaction.Id));
        TransactionItemRecord item = Assert.Single(items.List(result.Transaction.Id));
        Assert.Equal("File", item.ItemKind);
        Assert.Equal(source, item.OriginalPath);
        Assert.Equal(destination, item.CurrentPath);
        Assert.False(item.DestinationExistedBefore);
        Assert.NotNull(item.SizeAfter);
        Assert.NotNull(item.ModifiedUtcAfter);
    }

    [Fact]
    public void Undo_RemovesCopiedFileAndPersistsUndoStep()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "journaled copy undo");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, _, SafeCopyOperationRunner runner) = CreateRunner(root);
        SafeCopyOperationResult result = runner.Run(source, destination);

        TransactionRecord undone = runner.Undo(result.Plan);

        Assert.Equal("journaled copy undo", File.ReadAllText(source));
        Assert.False(File.Exists(destination));
        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.Equal(UndoStatus.Undone, undone.UndoStatus);

        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal(2, storedSteps.Count);
        Assert.Equal("UndoCopy", storedSteps[1].StepType);
        Assert.Equal("Completed", storedSteps[1].Status);
        Assert.Empty(payloads.ListByTransaction(result.Transaction.Id));
        Assert.Equal(TransactionStatus.Undone, transactions.Get(result.Transaction.Id)?.Status);
    }

    [Fact]
    public void RunAndUndo_OverwriteCopyPreservesAndRestoresOriginalDestination()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "new bytes");
        File.WriteAllText(destination, "original bytes");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, SafeCopyOperationRunner runner) = CreateRunner(root);

        SafeCopyOperationResult result = runner.Run(source, destination);

        Assert.Equal("new bytes", File.ReadAllText(destination));
        IReadOnlyList<TransactionStepRecord> executionSteps = steps.List(result.Transaction.Id);
        Assert.Equal(2, executionSteps.Count);
        Assert.Equal("PreserveDestination", executionSteps[0].StepType);
        Assert.Equal("Copy", executionSteps[1].StepType);
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        Assert.Equal("Active", payload.Status);
        Assert.True(File.Exists(payload.Path));
        TransactionItemRecord item = Assert.Single(items.List(result.Transaction.Id));
        Assert.True(item.DestinationExistedBefore);
        Assert.Equal(payload.Path, item.PayloadPath);

        TransactionRecord undone = runner.Undo(result.Plan);

        Assert.Equal("original bytes", File.ReadAllText(destination));
        Assert.Equal("new bytes", File.ReadAllText(source));
        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.Equal(UndoStatus.Undone, undone.UndoStatus);
        Assert.Equal("Restored", Assert.Single(payloads.ListByTransaction(result.Transaction.Id)).Status);
        Assert.Equal(3, steps.List(result.Transaction.Id).Count);
        Assert.Equal(TransactionStatus.Undone, transactions.Get(result.Transaction.Id)?.Status);
    }

    [Fact]
    public void Undo_WhenCopiedDestinationChanged_MarksTransactionAndStepFailed()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "journaled copy change");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository _, _, SafeCopyOperationRunner runner) = CreateRunner(root);
        SafeCopyOperationResult result = runner.Run(source, destination);
        File.WriteAllText(destination, "changed after copy");

        Assert.Throws<IOException>(() => runner.Undo(result.Plan));

        TransactionRecord stored = transactions.Get(result.Transaction.Id)!;
        Assert.Equal(TransactionStatus.Failed, stored.Status);
        Assert.Equal(UndoStatus.Available, stored.UndoStatus);
        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal("UndoCopy", storedSteps[1].StepType);
        Assert.Equal("Failed", storedSteps[1].Status);
    }

    [Fact]
    public void Recovery_WhenCopyFinishedBeforeStepCommit_CompletesTransactionAndUndoMetadata()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "recover copy");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, _) = CreateRunner(root);
        var copyService = new SafeCopyService(new PayloadStoreManager(Path.Combine(root, "payload-root")));
        SafeCopyPlan plan = copyService.Preflight(source, destination);
        File.Copy(source, destination);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        transactions.Upsert(new TransactionRecord(
            plan.TransactionId,
            now,
            now,
            OperationType.Copy,
            TransactionStatus.Executing,
            UndoStatus.UnavailableUnsupported,
            """{"text":"Copy recovery"}"""));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), plan.TransactionId, 1, "Copy", "Started", source, destination, null));

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Completed, recovered.Status);
        Assert.Equal(UndoStatus.Available, recovered.UndoStatus);
        Assert.Equal("Completed", Assert.Single(steps.List(plan.TransactionId)).Status);
        TransactionItemRecord item = Assert.Single(items.List(plan.TransactionId));
        Assert.False(item.DestinationExistedBefore);
        Assert.Equal(destination, item.CurrentPath);

        var runner = new SafeCopyOperationRunner(copyService, transactions, steps, payloads, items);
        TransactionRecord undone = runner.Undo(plan);

        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void Recovery_WhenCopyUndoFinishedBeforeStepCommit_CompletesUndoTransaction()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "recover copy undo");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, SafeCopyOperationRunner runner) = CreateRunner(root);
        SafeCopyOperationResult result = runner.Run(source, destination);
        TransactionRecord undoPlanning = TransactionStateMachine.Transition(result.Transaction, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
        transactions.Upsert(undoPlanning);
        TransactionRecord undoing = TransactionStateMachine.Transition(undoPlanning, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
        transactions.Upsert(undoing);
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), result.Transaction.Id, 2, "UndoCopy", "Started", destination, null, null));
        File.Delete(destination);

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Undone, recovered.Status);
        Assert.Equal(UndoStatus.Undone, recovered.UndoStatus);
        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal("Completed", storedSteps[1].Status);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void Recovery_WhenOverwriteCopyFinishedBeforeStepCommit_CompletesTransactionAndPayload()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "recover overwrite copy");
        File.WriteAllText(destination, "original overwrite copy");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, _) = CreateRunner(root);
        var copyService = new SafeCopyService(new PayloadStoreManager(Path.Combine(root, "payload-root")));
        SafeCopyPlan plan = copyService.Preflight(source, destination);
        File.Move(destination, plan.PreservedDestinationPayloadPath!);
        File.Copy(source, destination);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        transactions.Upsert(new TransactionRecord(
            plan.TransactionId,
            now,
            now,
            OperationType.Copy,
            TransactionStatus.Executing,
            UndoStatus.UnavailableUnsupported,
            """{"text":"Overwrite copy recovery"}"""));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), plan.TransactionId, 1, "PreserveDestination", "Started", destination, null, plan.PreservedDestinationPayloadPath));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), plan.TransactionId, 2, "Copy", "Started", source, destination, null));

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Completed, recovered.Status);
        Assert.Equal(UndoStatus.Available, recovered.UndoStatus);
        Assert.All(steps.List(plan.TransactionId), step => Assert.Equal("Completed", step.Status));
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(plan.TransactionId));
        Assert.Equal("Active", payload.Status);
        TransactionItemRecord item = Assert.Single(items.List(plan.TransactionId));
        Assert.True(item.DestinationExistedBefore);
        Assert.Equal(payload.Path, item.PayloadPath);

        var runner = new SafeCopyOperationRunner(copyService, transactions, steps, payloads, items);
        TransactionRecord undone = runner.Undo(plan);

        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.Equal("original overwrite copy", File.ReadAllText(destination));
    }

    [Fact]
    public void Recovery_WhenOverwriteCopyUndoFinishedBeforeStepCommit_CompletesUndoTransaction()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "recover overwrite copy undo");
        File.WriteAllText(destination, "original overwrite copy undo");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, SafeCopyOperationRunner runner) = CreateRunner(root);
        SafeCopyOperationResult result = runner.Run(source, destination);
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        TransactionRecord undoPlanning = TransactionStateMachine.Transition(result.Transaction, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
        transactions.Upsert(undoPlanning);
        TransactionRecord undoing = TransactionStateMachine.Transition(undoPlanning, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
        transactions.Upsert(undoing);
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), result.Transaction.Id, 3, "UndoCopy", "Started", destination, result.Plan.PreservedDestinationPayloadPath, result.Plan.PreservedDestinationPayloadPath));
        File.Delete(destination);
        File.Move(result.Plan.PreservedDestinationPayloadPath!, destination);

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Undone, recovered.Status);
        Assert.Equal(UndoStatus.Undone, recovered.UndoStatus);
        Assert.Equal("Restored", payloads.Get(payload.Id)?.Status);
        Assert.Equal("original overwrite copy undo", File.ReadAllText(destination));
    }

    [Fact]
    public void Run_OverwriteWhenPayloadQuotaWouldBeExceeded_MarksNonReversibleAndDoesNotCopy()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "new bytes");
        File.WriteAllText(destination, "original bytes");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, _, SafeCopyOperationRunner runner) = CreateRunner(
            root,
            new RetentionSettings(TimeSpan.FromDays(30), 1));

        Assert.Throws<InvalidOperationException>(() => runner.Run(source, destination));

        Assert.Equal("new bytes", File.ReadAllText(source));
        Assert.Equal("original bytes", File.ReadAllText(destination));
        TransactionRecord stored = Assert.Single(transactions.ListRecent(10));
        Assert.Equal(TransactionStatus.NonReversible, stored.Status);
        Assert.Equal(UndoStatus.NonReversible, stored.UndoStatus);
        Assert.Empty(steps.List(stored.Id));
        Assert.Empty(payloads.ListByTransaction(stored.Id));
    }

    [Fact]
    public void Undo_WhenPreservedDestinationPayloadExpired_BlocksBeforeChangingFiles()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "new bytes");
        File.WriteAllText(destination, "original bytes");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, _, SafeCopyOperationRunner runner) = CreateRunner(root);
        SafeCopyOperationResult result = runner.Run(source, destination);
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        payloads.UpdateStatus(payload.Id, "Expired");
        transactions.UpdateUndoStatus(result.Transaction.Id, TransactionStatus.Expired, UndoStatus.Expired, DateTimeOffset.UtcNow);

        Assert.Throws<InvalidOperationException>(() => runner.Undo(result.Plan));

        Assert.Equal("new bytes", File.ReadAllText(destination));
        Assert.True(File.Exists(payload.Path));
        Assert.Equal(2, steps.List(result.Transaction.Id).Count);
        Assert.Equal(TransactionStatus.Expired, transactions.Get(result.Transaction.Id)?.Status);
    }

    private static (
        SqliteTransactionRepository Transactions,
        SqliteTransactionStepRepository Steps,
        SqlitePayloadRepository Payloads,
        SqliteTransactionItemRepository Items,
        SafeCopyOperationRunner Runner) CreateRunner(
        string root,
        RetentionSettings? retentionSettings = null)
    {
        var database = new SafeOpsDatabase(Path.Combine(root, "safeops.db"));
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var items = new SqliteTransactionItemRepository(database);
        var runner = new SafeCopyOperationRunner(
            new SafeCopyService(new PayloadStoreManager(Path.Combine(root, "payload-root"))),
            transactions,
            steps,
            payloads,
            items,
            retentionSettings: retentionSettings);
        return (transactions, steps, payloads, items, runner);
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Integration.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
