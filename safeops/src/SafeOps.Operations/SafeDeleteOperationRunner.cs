using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Storage;

namespace SafeOps.Operations;

public sealed class SafeDeleteOperationRunner
{
    private readonly SafeDeleteService _safeDelete;
    private readonly ITransactionRepository _transactions;
    private readonly ITransactionStepRepository _steps;
    private readonly IPayloadRepository _payloads;
    private readonly TimeProvider _timeProvider;
    private readonly RetentionSettings _retentionSettings;

    public SafeDeleteOperationRunner(
        SafeDeleteService safeDelete,
        ITransactionRepository transactions,
        ITransactionStepRepository steps,
        IPayloadRepository payloads,
        TimeProvider? timeProvider = null,
        RetentionSettings? retentionSettings = null)
    {
        _safeDelete = safeDelete;
        _transactions = transactions;
        _steps = steps;
        _payloads = payloads;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _retentionSettings = retentionSettings ?? RetentionSettings.Default;
    }

    public SafeDeleteOperationResult Run(string path)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        SafeDeletePlan plan = _safeDelete.Preflight(path);
        var transaction = new TransactionRecord(
            plan.TransactionId,
            now,
            now,
            OperationType.Delete,
            TransactionStatus.Preflighted,
            UndoStatus.UnavailableUnsupported,
            $$"""{"text":"Delete {{EscapeJson(plan.OriginalPath)}}"}""");
        _transactions.Upsert(transaction);

        if (!new RetentionManager(_payloads, _transactions).IsWithinQuota(plan.Bytes, _retentionSettings))
        {
            transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.NonReversible, _timeProvider.GetUtcNow());
            _transactions.Upsert(transaction);
            throw new InvalidOperationException("Safe File Undo cannot create an exact undo payload because the payload quota would be exceeded.");
        }

        Guid stepId = Guid.NewGuid();
        _steps.Add(new TransactionStepRecord(
            stepId,
            plan.TransactionId,
            1,
            "MoveToPayload",
            "Pending",
            plan.OriginalPath,
            null,
            plan.PayloadPath));

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Executing, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        _steps.UpdateStatus(stepId, "Started");

        try
        {
            _safeDelete.Execute(plan);
        }
        catch
        {
            OperationFailureRecorder.MarkFailed(_transactions, _steps, transaction, stepId, _timeProvider);
            throw;
        }

        _steps.UpdateStatus(stepId, "Completed");
        _payloads.Upsert(new PayloadRecord(
            Guid.NewGuid(),
            plan.TransactionId,
            plan.PayloadPath,
            plan.Bytes,
            _timeProvider.GetUtcNow(),
            _timeProvider.GetUtcNow().Add(RetentionSettings.Default.PayloadRetention),
            false,
            "Active"));

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Completed, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        return new SafeDeleteOperationResult(transaction, plan);
    }

    public TransactionRecord Undo(SafeDeletePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        TransactionRecord transaction = _transactions.Get(plan.TransactionId)
            ?? throw new InvalidOperationException($"Transaction was not found: {plan.TransactionId}");
        IReadOnlyList<PayloadRecord> payloads = _payloads.ListByTransaction(plan.TransactionId);
        UndoAvailabilityGuard.EnsureUndoAvailable(transaction, payloads);

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.UndoPlanning, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);

        Guid stepId = Guid.NewGuid();
        _steps.Add(new TransactionStepRecord(
            stepId,
            plan.TransactionId,
            _steps.List(plan.TransactionId).Count + 1,
            "RestoreFromPayload",
            "Pending",
            plan.PayloadPath,
            plan.OriginalPath,
            plan.PayloadPath));

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undoing, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        _steps.UpdateStatus(stepId, "Started");

        try
        {
            _safeDelete.Undo(plan);
        }
        catch
        {
            OperationFailureRecorder.MarkFailed(_transactions, _steps, transaction, stepId, _timeProvider);
            throw;
        }

        _steps.UpdateStatus(stepId, "Completed");
        foreach (PayloadRecord payload in payloads)
        {
            _payloads.UpdateStatus(payload.Id, "Restored");
        }

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undone, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        return transaction;
    }

    private static string EscapeJson(string value)
    {
        return value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
    }
}
