using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Operations;
using SafeOps.Storage;

namespace SafeOps.Integration.Tests;

public sealed class SafeDeleteOperationRunnerTests
{
    [Fact]
    public void Run_DeletesFileAndPersistsTransactionStepAndPayload()
    {
        string root = CreateRoot();
        string databasePath = Path.Combine(root, "safeops.db");
        string payloadRoot = Path.Combine(root, "payload-root");
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "journaled delete");

        var database = new SafeOpsDatabase(databasePath);
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var runner = new SafeDeleteOperationRunner(
            new SafeDeleteService(new PayloadStoreManager(payloadRoot)),
            transactions,
            steps,
            payloads);

        SafeDeleteOperationResult result = runner.Run(source);

        Assert.False(File.Exists(source));
        Assert.True(File.Exists(result.Plan.PayloadPath));

        TransactionRecord? storedTransaction = transactions.Get(result.Transaction.Id);
        Assert.NotNull(storedTransaction);
        Assert.Equal(TransactionStatus.Completed, storedTransaction.Status);
        Assert.Equal(UndoStatus.Available, storedTransaction.UndoStatus);

        TransactionStepRecord step = Assert.Single(steps.List(result.Transaction.Id));
        Assert.Equal("MoveToPayload", step.StepType);
        Assert.Equal("Completed", step.Status);
        Assert.Equal(source, step.FromPath);
        Assert.Equal(result.Plan.PayloadPath, step.PayloadPath);

        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        Assert.Equal(result.Plan.PayloadPath, payload.Path);
        Assert.Equal("Active", payload.Status);
        Assert.Equal(new FileInfo(result.Plan.PayloadPath).Length, payload.Bytes);
    }

    [Fact]
    public void Undo_RestoresFileAndPersistsUndoStep()
    {
        string root = CreateRoot();
        string databasePath = Path.Combine(root, "safeops.db");
        string payloadRoot = Path.Combine(root, "payload-root");
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "journaled restore");

        var database = new SafeOpsDatabase(databasePath);
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var runner = new SafeDeleteOperationRunner(
            new SafeDeleteService(new PayloadStoreManager(payloadRoot)),
            transactions,
            steps,
            payloads);
        SafeDeleteOperationResult result = runner.Run(source);

        TransactionRecord undone = runner.Undo(result.Plan);

        Assert.True(File.Exists(source));
        Assert.Equal("journaled restore", File.ReadAllText(source));
        Assert.False(File.Exists(result.Plan.PayloadPath));
        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.Equal(UndoStatus.Undone, undone.UndoStatus);

        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal(2, storedSteps.Count);
        Assert.Equal("RestoreFromPayload", storedSteps[1].StepType);
        Assert.Equal("Completed", storedSteps[1].Status);

        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        Assert.Equal("Restored", payload.Status);
    }

    [Fact]
    public void Undo_WhenPayloadMissing_MarksTransactionAndStepFailed()
    {
        string root = CreateRoot();
        string databasePath = Path.Combine(root, "safeops.db");
        string payloadRoot = Path.Combine(root, "payload-root");
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "missing payload");

        var database = new SafeOpsDatabase(databasePath);
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var runner = new SafeDeleteOperationRunner(
            new SafeDeleteService(new PayloadStoreManager(payloadRoot)),
            transactions,
            steps,
            payloads);
        SafeDeleteOperationResult result = runner.Run(source);
        File.Delete(result.Plan.PayloadPath);

        Assert.Throws<FileNotFoundException>(() => runner.Undo(result.Plan));

        TransactionRecord stored = transactions.Get(result.Transaction.Id)!;
        Assert.Equal(TransactionStatus.Failed, stored.Status);
        Assert.Equal(UndoStatus.Available, stored.UndoStatus);
        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal("RestoreFromPayload", storedSteps[1].StepType);
        Assert.Equal("Failed", storedSteps[1].Status);
    }

    [Fact]
    public void Recovery_WhenDeleteFinishedBeforeStepCommit_CompletesTransactionAndUndoPayload()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "recover delete");
        var database = new SafeOpsDatabase(Path.Combine(root, "safeops.db"));
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var items = new SqliteTransactionItemRepository(database);
        var deleteService = new SafeDeleteService(new PayloadStoreManager(Path.Combine(root, "payload-root")));
        SafeDeletePlan plan = deleteService.Preflight(source);
        File.Move(source, plan.PayloadPath);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var executing = new TransactionRecord(
            plan.TransactionId,
            now,
            now,
            OperationType.Delete,
            TransactionStatus.Executing,
            UndoStatus.UnavailableUnsupported,
            """{"text":"Delete recovery"}""");
        transactions.Upsert(executing);
        Guid stepId = Guid.NewGuid();
        steps.Add(new TransactionStepRecord(stepId, plan.TransactionId, 1, "MoveToPayload", "Started", source, null, plan.PayloadPath));

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Completed, recovered.Status);
        Assert.Equal(UndoStatus.Available, recovered.UndoStatus);
        Assert.Equal("Completed", Assert.Single(steps.List(plan.TransactionId)).Status);
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(plan.TransactionId));
        Assert.Equal("Active", payload.Status);
        Assert.Equal(plan.PayloadPath, payload.Path);

        var runner = new SafeDeleteOperationRunner(deleteService, transactions, steps, payloads);
        TransactionRecord undone = runner.Undo(plan);

        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.True(File.Exists(source));
        Assert.Equal("recover delete", File.ReadAllText(source));
    }

    [Fact]
    public void Recovery_WhenDeleteUndoFinishedBeforeStepCommit_CompletesUndoTransaction()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "recover delete undo");
        var database = new SafeOpsDatabase(Path.Combine(root, "safeops.db"));
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var items = new SqliteTransactionItemRepository(database);
        var runner = new SafeDeleteOperationRunner(
            new SafeDeleteService(new PayloadStoreManager(Path.Combine(root, "payload-root"))),
            transactions,
            steps,
            payloads);
        SafeDeleteOperationResult result = runner.Run(source);
        TransactionRecord undoPlanning = TransactionStateMachine.Transition(result.Transaction, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
        transactions.Upsert(undoPlanning);
        TransactionRecord undoing = TransactionStateMachine.Transition(undoPlanning, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
        transactions.Upsert(undoing);
        Guid undoStepId = Guid.NewGuid();
        steps.Add(new TransactionStepRecord(undoStepId, result.Transaction.Id, 2, "RestoreFromPayload", "Started", result.Plan.PayloadPath, source, result.Plan.PayloadPath));
        File.Move(result.Plan.PayloadPath, source);

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items, payloads).RecoverInterruptedTransactions());

        Assert.Equal(TransactionStatus.Undone, recovered.Status);
        Assert.Equal(UndoStatus.Undone, recovered.UndoStatus);
        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal("Completed", storedSteps[1].Status);
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        Assert.Equal("Restored", payload.Status);
        Assert.True(File.Exists(source));
        Assert.Equal("recover delete undo", File.ReadAllText(source));
    }

    [Fact]
    public void Run_WhenPayloadQuotaWouldBeExceeded_MarksNonReversibleAndDoesNotDelete()
    {
        string root = CreateRoot();
        string databasePath = Path.Combine(root, "safeops.db");
        string payloadRoot = Path.Combine(root, "payload-root");
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "too large");

        var database = new SafeOpsDatabase(databasePath);
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var runner = new SafeDeleteOperationRunner(
            new SafeDeleteService(new PayloadStoreManager(payloadRoot)),
            transactions,
            steps,
            payloads,
            retentionSettings: new RetentionSettings(TimeSpan.FromDays(30), 1));

        Assert.Throws<InvalidOperationException>(() => runner.Run(source));

        Assert.Equal("too large", File.ReadAllText(source));
        TransactionRecord stored = Assert.Single(transactions.ListRecent(10));
        Assert.Equal(TransactionStatus.NonReversible, stored.Status);
        Assert.Equal(UndoStatus.NonReversible, stored.UndoStatus);
        Assert.Empty(steps.List(stored.Id));
        Assert.Empty(payloads.ListByTransaction(stored.Id));
    }

    [Fact]
    public void Undo_WhenPayloadExpired_BlocksBeforeRestoring()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "expired delete");
        var database = new SafeOpsDatabase(Path.Combine(root, "safeops.db"));
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var runner = new SafeDeleteOperationRunner(
            new SafeDeleteService(new PayloadStoreManager(Path.Combine(root, "payload-root"))),
            transactions,
            steps,
            payloads);
        SafeDeleteOperationResult result = runner.Run(source);
        PayloadRecord payload = Assert.Single(payloads.ListByTransaction(result.Transaction.Id));
        payloads.UpdateStatus(payload.Id, "Expired");
        transactions.UpdateUndoStatus(result.Transaction.Id, TransactionStatus.Expired, UndoStatus.Expired, DateTimeOffset.UtcNow);

        Assert.Throws<InvalidOperationException>(() => runner.Undo(result.Plan));

        Assert.False(File.Exists(source));
        Assert.True(File.Exists(result.Plan.PayloadPath));
        Assert.Single(steps.List(result.Transaction.Id));
        Assert.Equal(TransactionStatus.Expired, transactions.Get(result.Transaction.Id)?.Status);
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Integration.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
