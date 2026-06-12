using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Storage;

namespace SafeOps.Operations;

public sealed class SafeReplaceOperationRunner
{
    private readonly SafeReplaceService _safeReplace;
    private readonly ITransactionRepository _transactions;
    private readonly ITransactionStepRepository _steps;
    private readonly IPayloadRepository _payloads;
    private readonly TimeProvider _timeProvider;

    public SafeReplaceOperationRunner(
        SafeReplaceService safeReplace,
        ITransactionRepository transactions,
        ITransactionStepRepository steps,
        IPayloadRepository payloads,
        TimeProvider? timeProvider = null)
    {
        _safeReplace = safeReplace;
        _transactions = transactions;
        _steps = steps;
        _payloads = payloads;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public SafeReplaceOperationResult Run(string replacementPath, string destinationPath)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        SafeCopyPlan plan = _safeReplace.Preflight(replacementPath, destinationPath);
        var transaction = new TransactionRecord(
            plan.TransactionId,
            now,
            now,
            OperationType.Replace,
            TransactionStatus.Preflighted,
            UndoStatus.UnavailableUnsupported,
            $$"""{"text":"Replace {{EscapeJson(plan.DestinationPath)}} with {{EscapeJson(plan.SourcePath)}}"}""");
        _transactions.Upsert(transaction);

        Guid preserveStepId = Guid.NewGuid();
        _steps.Add(new TransactionStepRecord(
            preserveStepId,
            plan.TransactionId,
            1,
            "PreserveDestination",
            "Pending",
            plan.DestinationPath,
            null,
            plan.PreservedDestinationPayloadPath));

        Guid replaceStepId = Guid.NewGuid();
        _steps.Add(new TransactionStepRecord(
            replaceStepId,
            plan.TransactionId,
            2,
            "Replace",
            "Pending",
            plan.SourcePath,
            plan.DestinationPath,
            null));

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Executing, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        _steps.UpdateStatus(preserveStepId, "Started");
        _steps.UpdateStatus(replaceStepId, "Started");

        try
        {
            plan = _safeReplace.Execute(plan);
        }
        catch
        {
            _steps.UpdateStatus(preserveStepId, "Failed");
            OperationFailureRecorder.MarkFailed(_transactions, _steps, transaction, replaceStepId, _timeProvider);
            throw;
        }

        _steps.UpdateStatus(preserveStepId, "Completed");
        UpsertPreservedDestinationPayload(plan);
        _steps.UpdateStatus(replaceStepId, "Completed");
        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Completed, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        return new SafeReplaceOperationResult(transaction, plan);
    }

    public TransactionRecord Undo(SafeCopyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        TransactionRecord transaction = _transactions.Get(plan.TransactionId)
            ?? throw new InvalidOperationException($"Transaction was not found: {plan.TransactionId}");

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.UndoPlanning, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);

        Guid stepId = Guid.NewGuid();
        _steps.Add(new TransactionStepRecord(
            stepId,
            plan.TransactionId,
            _steps.List(plan.TransactionId).Count + 1,
            "UndoReplace",
            "Pending",
            plan.DestinationPath,
            plan.PreservedDestinationPayloadPath,
            plan.PreservedDestinationPayloadPath));

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undoing, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        _steps.UpdateStatus(stepId, "Started");

        try
        {
            _safeReplace.Undo(plan);
        }
        catch
        {
            OperationFailureRecorder.MarkFailed(_transactions, _steps, transaction, stepId, _timeProvider);
            throw;
        }

        _steps.UpdateStatus(stepId, "Completed");
        foreach (PayloadRecord payload in _payloads.ListByTransaction(plan.TransactionId))
        {
            _payloads.UpdateStatus(payload.Id, "Restored");
        }

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undone, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        return transaction;
    }

    private void UpsertPreservedDestinationPayload(SafeCopyPlan plan)
    {
        if (!plan.DestinationExistedBefore || string.IsNullOrWhiteSpace(plan.PreservedDestinationPayloadPath))
        {
            throw new InvalidOperationException("Replace requires a preserved destination payload path.");
        }

        long bytes = File.Exists(plan.PreservedDestinationPayloadPath)
            ? new FileInfo(plan.PreservedDestinationPayloadPath).Length
            : 0;
        _payloads.Upsert(new PayloadRecord(
            Guid.NewGuid(),
            plan.TransactionId,
            plan.PreservedDestinationPayloadPath,
            bytes,
            _timeProvider.GetUtcNow(),
            _timeProvider.GetUtcNow().Add(RetentionSettings.Default.PayloadRetention),
            false,
            "Active"));
    }

    private static string EscapeJson(string value)
    {
        return value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
    }
}
