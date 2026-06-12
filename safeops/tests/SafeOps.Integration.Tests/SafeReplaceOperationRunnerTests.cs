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
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SafeReplaceOperationRunner runner) = CreateRunner(root);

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
    }

    [Fact]
    public void Undo_RestoresReplacedDestinationAndPersistsUndoStep()
    {
        string root = CreateRoot();
        string replacement = Path.Combine(root, "replacement.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(replacement, "replacement undo bytes");
        File.WriteAllText(destination, "original undo bytes");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SafeReplaceOperationRunner runner) = CreateRunner(root);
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
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository _, SafeReplaceOperationRunner runner) = CreateRunner(root);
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
    public void Run_WhenPayloadQuotaWouldBeExceeded_MarksNonReversibleAndDoesNotReplace()
    {
        string root = CreateRoot();
        string replacement = Path.Combine(root, "replacement.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(replacement, "replacement bytes");
        File.WriteAllText(destination, "original bytes");
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SafeReplaceOperationRunner runner) = CreateRunner(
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
        (SqliteTransactionRepository transactions, SqliteTransactionStepRepository steps, SqlitePayloadRepository payloads, SafeReplaceOperationRunner runner) = CreateRunner(root);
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

    private static (SqliteTransactionRepository Transactions, SqliteTransactionStepRepository Steps, SqlitePayloadRepository Payloads, SafeReplaceOperationRunner Runner) CreateRunner(
        string root,
        RetentionSettings? retentionSettings = null)
    {
        var database = new SafeOpsDatabase(Path.Combine(root, "safeops.db"));
        database.Migrate();
        var transactions = new SqliteTransactionRepository(database);
        var steps = new SqliteTransactionStepRepository(database);
        var payloads = new SqlitePayloadRepository(database);
        var runner = new SafeReplaceOperationRunner(
            new SafeReplaceService(new PayloadStoreManager(Path.Combine(root, "payload-root"))),
            transactions,
            steps,
            payloads,
            retentionSettings: retentionSettings);
        return (transactions, steps, payloads, runner);
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Integration.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
