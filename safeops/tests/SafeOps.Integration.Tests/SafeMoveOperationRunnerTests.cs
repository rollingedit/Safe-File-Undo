using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Operations;
using SafeOps.Storage;

namespace SafeOps.Integration.Tests;

public sealed class SafeMoveOperationRunnerTests
{
    [Fact]
    public void Run_MovesFileAndPersistsTransactionAndStep()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "journaled move");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SqliteTransactionItemRepository items, SafeMoveOperationRunner runner) = CreateRunner(root);

        SafeMoveOperationResult result = runner.Run(source, destination);

        Assert.False(File.Exists(source));
        Assert.Equal("journaled move", File.ReadAllText(destination));
        TransactionRecord? storedTransaction = transactions.Get(result.Transaction.Id);
        Assert.NotNull(storedTransaction);
        Assert.Equal(TransactionStatus.Completed, storedTransaction.Status);
        Assert.Equal(UndoStatus.Available, storedTransaction.UndoStatus);

        TransactionStepRecord step = Assert.Single(steps.List(result.Transaction.Id));
        Assert.Equal("Move", step.StepType);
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
    public void Undo_RestoresMovedFileAndPersistsUndoStep()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "journaled move undo");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, _, _, SafeMoveOperationRunner runner) = CreateRunner(root);
        SafeMoveOperationResult result = runner.Run(source, destination);

        TransactionRecord undone = runner.Undo(result.Plan);

        Assert.Equal("journaled move undo", File.ReadAllText(source));
        Assert.False(File.Exists(destination));
        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.Equal(UndoStatus.Undone, undone.UndoStatus);

        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal(2, storedSteps.Count);
        Assert.Equal("UndoMove", storedSteps[1].StepType);
        Assert.Equal("Completed", storedSteps[1].Status);
        Assert.Equal(destination, storedSteps[1].FromPath);
        Assert.Equal(source, storedSteps[1].ToPath);
        Assert.Equal(TransactionStatus.Undone, transactions.Get(result.Transaction.Id)?.Status);
    }

    [Fact]
    public void Undo_WhenOriginalPathOccupied_MarksTransactionAndStepFailed()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "journaled move conflict");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, _, _, SafeMoveOperationRunner runner) = CreateRunner(root);
        SafeMoveOperationResult result = runner.Run(source, destination);
        File.WriteAllText(source, "conflict");

        Assert.Throws<IOException>(() => runner.Undo(result.Plan));

        TransactionRecord stored = transactions.Get(result.Transaction.Id)!;
        Assert.Equal(TransactionStatus.Failed, stored.Status);
        Assert.Equal(UndoStatus.Available, stored.UndoStatus);
        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal("UndoMove", storedSteps[1].StepType);
        Assert.Equal("Failed", storedSteps[1].Status);
    }

    [Fact]
    public void Recovery_WhenMoveFinishedBeforeStepCommit_CompletesTransactionAndUndoMetadata()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "move recovery");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, _, SqliteTransactionItemRepository items, SafeMoveOperationRunner runner) = CreateRunner(root);
        Guid transactionId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        transactions.Upsert(new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.Move,
            TransactionStatus.Executing,
            UndoStatus.UnavailableUnsupported,
            """{"text":"Move recovery"}"""));
        Guid stepId = Guid.NewGuid();
        steps.Add(new TransactionStepRecord(stepId, transactionId, 1, "Move", "Started", source, destination, null));
        File.Move(source, destination);

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, items).RecoverMoveAndRenameTransactions());

        Assert.Equal(transactionId, recovered.Id);
        Assert.Equal(TransactionStatus.Completed, recovered.Status);
        Assert.Equal(UndoStatus.Available, recovered.UndoStatus);
        Assert.Equal("Completed", Assert.Single(steps.List(transactionId)).Status);
        TransactionItemRecord item = Assert.Single(items.List(transactionId));
        Assert.Equal(source, item.OriginalPath);
        Assert.Equal(destination, item.CurrentPath);
        Assert.NotNull(item.SizeAfter);

        var plan = new SafeMovePlan(
            transactionId,
            source,
            destination,
            false,
            new FileSnapshot(item.SizeAfter!.Value, item.ModifiedUtcAfter!.Value.UtcDateTime),
            false,
            null);
        TransactionRecord undone = runner.Undo(plan);

        Assert.Equal(TransactionStatus.Undone, undone.Status);
        Assert.Equal("move recovery", File.ReadAllText(source));
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void Recovery_WhenMoveUndoFinishedBeforeStepCommit_CompletesUndoTransaction()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "move undo recovery");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, _, _, SafeMoveOperationRunner runner) = CreateRunner(root);
        SafeMoveOperationResult result = runner.Run(source, destination);
        TransactionRecord undoPlanning = TransactionStateMachine.Transition(result.Transaction, TransactionStatus.UndoPlanning, DateTimeOffset.UtcNow);
        transactions.Upsert(undoPlanning);
        TransactionRecord undoing = TransactionStateMachine.Transition(undoPlanning, TransactionStatus.Undoing, DateTimeOffset.UtcNow);
        transactions.Upsert(undoing);
        Guid undoStepId = Guid.NewGuid();
        steps.Add(new TransactionStepRecord(undoStepId, result.Transaction.Id, 2, "UndoMove", "Started", destination, source, null));
        File.Move(destination, source);

        TransactionRecord recovered = Assert.Single(new OperationRecoveryService(transactions, steps, new SqliteTransactionItemRepository(new SafeOpsDatabase(Path.Combine(root, "safeops.db")))).RecoverMoveAndRenameTransactions());

        Assert.Equal(TransactionStatus.Undone, recovered.Status);
        Assert.Equal(UndoStatus.Undone, recovered.UndoStatus);
        IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(result.Transaction.Id);
        Assert.Equal("Completed", storedSteps[1].Status);
        Assert.Equal("move undo recovery", File.ReadAllText(source));
        Assert.False(File.Exists(destination));
    }

    private static (
        SqliteTransactionRepository Transactions,
        SqliteTransactionStepRepository Steps,
        SqlitePayloadRepository Payloads,
        SqliteTransactionItemRepository Items,
        SafeMoveOperationRunner Runner) CreateRunner(string root)
    {
        var database = new SafeOpsDatabase(Path.Combine(root, "safeops.db"));
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var items = new SqliteTransactionItemRepository(database);
        return (transactions, steps, payloads, items, new SafeMoveOperationRunner(new SafeMoveService(), transactions, steps, items));
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Integration.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
