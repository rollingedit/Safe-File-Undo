using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Storage;

namespace SafeOps.Operations;

public sealed class SafeRenameOperationRunner
{
    private readonly SafeRenameService _safeRename;
    private readonly ITransactionRepository _transactions;
    private readonly ITransactionStepRepository _steps;
    private readonly ITransactionItemRepository? _items;
    private readonly TimeProvider _timeProvider;

    public SafeRenameOperationRunner(
        SafeRenameService safeRename,
        ITransactionRepository transactions,
        ITransactionStepRepository steps,
        ITransactionItemRepository? items = null,
        TimeProvider? timeProvider = null)
    {
        _safeRename = safeRename;
        _transactions = transactions;
        _steps = steps;
        _items = items;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public SafeRenameOperationResult Run(string sourcePath, string newName)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        SafeMovePlan plan = _safeRename.Preflight(sourcePath, newName);
        var transaction = new TransactionRecord(
            plan.TransactionId,
            now,
            now,
            OperationType.Rename,
            TransactionStatus.Preflighted,
            UndoStatus.UnavailableUnsupported,
            $$"""{"text":"Rename {{EscapeJson(plan.SourcePath)}} to {{EscapeJson(Path.GetFileName(plan.DestinationPath))}}"}""");
        _transactions.Upsert(transaction);

        Guid stepId = Guid.NewGuid();
        _steps.Add(new TransactionStepRecord(
            stepId,
            plan.TransactionId,
            1,
            "Rename",
            "Pending",
            plan.SourcePath,
            plan.DestinationPath,
            null));

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Executing, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        _steps.UpdateStatus(stepId, "Started");

        try
        {
            plan = _safeRename.Execute(plan);
        }
        catch
        {
            OperationFailureRecorder.MarkFailed(_transactions, _steps, transaction, stepId, _timeProvider);
            throw;
        }

        _steps.UpdateStatus(stepId, "Completed");
        AddUndoMetadata(plan);
        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Completed, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        return new SafeRenameOperationResult(transaction, plan);
    }

    public TransactionRecord Undo(SafeMovePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        TransactionRecord transaction = _transactions.Get(plan.TransactionId)
            ?? throw new InvalidOperationException($"Transaction was not found: {plan.TransactionId}");
        UndoAvailabilityGuard.EnsureUndoAvailable(transaction);

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.UndoPlanning, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);

        Guid stepId = Guid.NewGuid();
        _steps.Add(new TransactionStepRecord(
            stepId,
            plan.TransactionId,
            _steps.List(plan.TransactionId).Count + 1,
            "UndoRename",
            "Pending",
            plan.DestinationPath,
            plan.SourcePath,
            null));

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undoing, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        _steps.UpdateStatus(stepId, "Started");

        try
        {
            _safeRename.Undo(plan);
        }
        catch
        {
            OperationFailureRecorder.MarkFailed(_transactions, _steps, transaction, stepId, _timeProvider);
            throw;
        }

        _steps.UpdateStatus(stepId, "Completed");
        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undone, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        return transaction;
    }

    private static string EscapeJson(string value)
    {
        return value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
    }

    private void AddUndoMetadata(SafeMovePlan plan)
    {
        if (_items is null)
        {
            return;
        }

        _items.Add(new TransactionItemRecord(
            Guid.NewGuid(),
            plan.TransactionId,
            plan.IsDirectory ? "Directory" : "File",
            plan.SourcePath,
            plan.DestinationPath,
            plan.SourcePath,
            plan.DestinationPath,
            null,
            true,
            false,
            null,
            plan.DestinationSnapshotAfterMove?.Length,
            null,
            null,
            plan.DestinationSnapshotAfterMove is null ? null : new DateTimeOffset(plan.DestinationSnapshotAfterMove.LastWriteTimeUtc, TimeSpan.Zero),
            null,
            null,
            null,
            null,
            null,
            "Completed",
            null));
    }
}
