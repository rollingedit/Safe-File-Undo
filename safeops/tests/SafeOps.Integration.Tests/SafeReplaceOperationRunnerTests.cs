using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Operations;
using SafeOps.Storage;

namespace SafeOps.Integration.Tests;

public sealed class SafeReplaceOperationRunnerTests
{
    [Fact]
    public void Run_ReplacesDestinationAndPersistsTransactionStepsAndPayload()
    {
        string root = CreateRoot();
        string replacement = Path.Combine(root, "replacement.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(replacement, "replacement bytes");
        File.WriteAllText(destination, "original bytes");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, SafeReplaceOperationRunner runner) = CreateRunner(root);

        SafeReplaceOperationResult result = runner.Run(replacement, destination);

        Assert.Equal("replacement bytes", File.ReadAllText(destination));
        Assert.Equal("replacement bytes", File.ReadAllText(replacement));
        TransactionRecord? storedTransaction = transactions.Get(result.Transaction.Id);
        Assert.NotNull(storedTransaction);
        Assert.Equal(OperationType.Replace, storedTransaction.OperationType);
        Assert.Equal(TransactionStatus.Completed, storedTransaction.Status);
        Assert.Equal(UndoStatus.Available, storedTransaction.UndoStatus);

        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal(2, storedSteps.Count);
        Assert.Equal("PreserveDestination", storedSteps[0].StepType);
        Assert.Equal("Replace", storedSteps[1].StepType);
        Assert.All(storedSteps, step => Assert.Equal("Completed", step.Status));

        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        Assert.Equal(result.Plan.PreservedDestinationPayloadPath, payload.Path);
        Assert.Equal("Active", payload.Status);
        Assert.True(File.Exists(payload.Path));
        TransactionItemRecord item = Assert.Single(items.List(result.Transaction.Id));
        Assert.Equal("File", item.ItemKind);
        Assert.Equal(replacement, item.OriginalPath);
        Assert.Equal(destination, item.CurrentPath);
        Assert.True(item.DestinationExistedBefore);
        Assert.Equal(payload.Path, item.PayloadPath);
        Assert.NotNull(item.SizeAfter);
        Assert.NotNull(item.ModifiedUtcAfter);
    }

    [Fact]
    public void Undo_RestoresReplacedDestinationAndPersistsUndoStep()
    {
        string root = CreateRoot();
        string replacement = Path.Combine(root, "replacement.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(replacement, "replacement undo bytes");
        File.WriteAllText(destination, "original undo bytes");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, _, SafeReplaceOperationRunner runner) = CreateRunner(root);
        SafeReplaceOperationResult result = runner.Run(replacement, destination);

        TransactionRecord undone = runner.Undo(result.Plan);

        Assert.Equal("original undo bytes", File.ReadAllText(destination));
        Assert.Equal("replacement undo bytes", File.ReadAllText(replacement));
        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.Equal(UndoStatus.Undone, undone.UndoStatus);

        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal(3, storedSteps.Count);
        Assert.Equal("UndoReplace", storedSteps[2].StepType);
        Assert.Equal("Completed", storedSteps[2].Status);
        Assert.Equal("Restored", Assert.Single(payloads.ListByTransaction(result.Transaction.Id)).Status);
        Assert.Equal(TransactionStatus.Undone, transactions.Get(result.Transaction.Id)?.Status);
    }

    [Fact]
    public void Undo_WhenDestinationChanged_MarksTransactionAndStepFailed()
    {
        string root = CreateRoot();
        string replacement = Path.Combine(root, "replacement.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(replacement, "replacement bytes");
        File.WriteAllText(destination, "original bytes");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository _, _, SafeReplaceOperationRunner runner) = CreateRunner(root);
        SafeReplaceOperationResult result = runner.Run(replacement, destination);
        File.WriteAllText(destination, "changed replacement");

        Assert.Throws<IOException>(() => runner.Undo(result.Plan));

        TransactionRecord stored = transactions.Get(result.Transaction.Id)!;
        Assert.Equal(TransactionStatus.Failed, stored.Status);
        Assert.Equal(UndoStatus.Available, stored.UndoStatus);
        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal("UndoReplace", storedSteps[2].StepType);
        Assert.Equal("Failed", storedSteps[2].Status);
    }

    [Fact]
    public void Recovery_WhenReplaceFinishedBeforeStepCommit_CompletesTransactionAndPayload()
    {
        string root = CreateRoot();
        string replacement = Path.Combine(root, "replacement.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(replacement, "recover replace");
        File.WriteAllText(destination, "original replace");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, _) = CreateRunner(root);
        var replaceService = new SafeReplaceService(new PayloadStoreManager(Path.Combine(root, "payload-root")));
        SafeCopyPlan plan = replaceService.Preflight(replacement, destination);
        File.Move(destination, plan.PreservedDestinationPayloadPath!);
        File.Copy(replacement, destination);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        transactions.Upsert(new TransactionRecord(
            plan.TransactionId,
            now,
            now,
            OperationType.Replace,
            TransactionStatus.Executing,
            UndoStatus.UnavailableUnsupported,
            """{"text":"Replace recovery"}"""));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), plan.TransactionId, 1, "PreserveDestination", "Started", destination, null, plan.PreservedDestinationPayloadPath));
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), plan.TransactionId, 2, "Replace", "Started", replacement, destination, null));

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Completed, recovered.Status);
        Assert.Equal(UndoStatus.Available, recovered.UndoStatus);
        Assert.All(steps.List(plan.TransactionId), step => Assert.Equal("Completed", step.Status));
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(plan.TransactionId));
        Assert.Equal("Active", payload.Status);
        TransactionItemRecord item = Assert.Single(items.List(plan.TransactionId));
        Assert.True(item.DestinationExistedBefore);
        Assert.Equal(payload.Path, item.PayloadPath);

        var runner = new SafeReplaceOperationRunner(replaceService, transactions, steps, payloads, items);
        TransactionRecord undone = runner.Undo(plan);

        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.Equal("original replace", File.ReadAllText(destination));
    }

    [Fact]
    public void Recovery_WhenReplaceUndoFinishedBeforeStepCommit_CompletesUndoTransaction()
    {
        string root = CreateRoot();
        string replacement = Path.Combine(root, "replacement.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(replacement, "recover replace undo");
        File.WriteAllText(destination, "original replace undo");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, SafeReplaceOperationRunner runner) = CreateRunner(root);
        SafeReplaceOperationResult result = runner.Run(replacement, destination);
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        TransactionRecord undoPlanning = TransactionStateMachine.Transition(result.Transaction, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
        transactions.Upsert(undoPlanning);
        TransactionRecord undoing = TransactionStateMachine.Transition(undoPlanning, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
        transactions.Upsert(undoing);
        steps.Add(new TransactionStepRecord(Guid.NewGuid(), result.Transaction.Id, 3, "UndoReplace", "Started", destination, result.Plan.PreservedDestinationPayloadPath, result.Plan.PreservedDestinationPayloadPath));
        File.Delete(destination);
        File.Move(result.Plan.PreservedDestinationPayloadPath!, destination);

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Undone, recovered.Status);
        Assert.Equal(UndoStatus.Undone, recovered.UndoStatus);
        Assert.Equal("Restored", payloads.Get(payload.Id)?.Status);
        Assert.Equal("original replace undo", File.ReadAllText(destination));
    }

    [Fact]
    public void Run_WhenPayloadQuotaWouldBeExceeded_MarksNonReversibleAndDoesNotReplace()
    {
        string root = CreateRoot();
        string replacement = Path.Combine(root, "replacement.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(replacement, "replacement bytes");
        File.WriteAllText(destination, "original bytes");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, _, SafeReplaceOperationRunner runner) = CreateRunner(
            root,
            new RetentionSettings(TimeSpan.FromDays(30), 1));

        Assert.Throws<InvalidOperationException>(() => runner.Run(replacement, destination));

        Assert.Equal("replacement bytes", File.ReadAllText(replacement));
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
        string replacement = Path.Combine(root, "replacement.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(replacement, "replacement bytes");
        File.WriteAllText(destination, "original bytes");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, _, SafeReplaceOperationRunner runner) = CreateRunner(root);
        SafeReplaceOperationResult result = runner.Run(replacement, destination);
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        payloads.UpdateStatus(payload.Id, "Expired");
        transactions.UpdateUndoStatus(result.Transaction.Id, TransactionStatus.Expired, UndoStatus.Expired, DateTimeOffset.UtcNow);

        Assert.Throws<InvalidOperationException>(() => runner.Undo(result.Plan));

        Assert.Equal("replacement bytes", File.ReadAllText(destination));
        Assert.True(File.Exists(payload.Path));
        Assert.Equal(2, steps.List(result.Transaction.Id).Count);
        Assert.Equal(TransactionStatus.Expired, transactions.Get(result.Transaction.Id)?.Status);
    }

    private static (
        SqliteTransactionRepository Transactions,
        SqliteTransactionStepRepository Steps,
        SqlitePayloadRepository Payloads,
        SqliteTransactionItemRepository Items,
        SafeReplaceOperationRunner Runner) CreateRunner(
        string root,
        RetentionSettings? retentionSettings = null)
    {
        var database = new SafeOpsDatabase(Path.Combine(root, "safeops.db"));
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var items = new SqliteTransactionItemRepository(database);
        var runner = new SafeReplaceOperationRunner(
            new SafeReplaceService(new PayloadStoreManager(Path.Combine(root, "payload-root"))),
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
