using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Storage;

namespace SafeOps.Operations;

public sealed class SafeCopyOperationRunner
{
    private readonly SafeCopyService _safeCopy;
    private readonly ITransactionRepository _transactions;
    private readonly ITransactionStepRepository _steps;
    private readonly IPayloadRepository _payloads;
    private readonly ITransactionItemRepository? _items;
    private readonly TimeProvider _timeProvider;
    private readonly RetentionSettings _retentionSettings;

    public SafeCopyOperationRunner(
        SafeCopyService safeCopy,
        ITransactionRepository transactions,
        ITransactionStepRepository steps,
        IPayloadRepository payloads,
        ITransactionItemRepository? items = null,
        TimeProvider? timeProvider = null,
        RetentionSettings? retentionSettings = null)
    {
        _safeCopy = safeCopy;
        _transactions = transactions;
        _steps = steps;
        _payloads = payloads;
        _items = items;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _retentionSettings = retentionSettings ?? RetentionSettings.Default;
    }

    public SafeCopyOperationResult Run(string sourcePath, string destinationPath)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        SafeCopyPlan plan = _safeCopy.Preflight(sourcePath, destinationPath);
        var transaction = new TransactionRecord(
            plan.TransactionId,
            now,
            now,
            OperationType.Copy,
            TransactionStatus.Preflighted,
            UndoStatus.UnavailableUnsupported,
            $$"""{"text":"Copy {{EscapeJson(plan.SourcePath)}} to {{EscapeJson(plan.DestinationPath)}}"}""");
        _transactions.Upsert(transaction);

        long preservedDestinationBytes = plan.DestinationExistedBefore ? GetPathBytes(plan.DestinationPath) : 0;
        if (preservedDestinationBytes > 0 && !new RetentionManager(_payloads, _transactions).IsWithinQuota(preservedDestinationBytes, _retentionSettings))
        {
            transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.NonReversible, _timeProvider.GetUtcNow());
            _transactions.Upsert(transaction);
            throw new InvalidOperationException("Safe File Undo cannot preserve the existing destination because the payload quota would be exceeded.");
        }

        int stepOrder = 1;
        Guid? preserveStepId = null;
        if (plan.DestinationExistedBefore)
        {
            preserveStepId = Guid.NewGuid();
            _steps.Add(new TransactionStepRecord(
                preserveStepId.Value,
                plan.TransactionId,
                stepOrder++,
                "PreserveDestination",
                "Pending",
                plan.DestinationPath,
                null,
                plan.PreservedDestinationPayloadPath));
        }

        Guid copyStepId = Guid.NewGuid();
        _steps.Add(new TransactionStepRecord(
            copyStepId,
            plan.TransactionId,
            stepOrder,
            "Copy",
            "Pending",
            plan.SourcePath,
            plan.DestinationPath,
            null));

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Executing, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        if (preserveStepId is not null)
        {
            _steps.UpdateStatus(preserveStepId.Value, "Started");
        }

        _steps.UpdateStatus(copyStepId, "Started");

        try
        {
            plan = _safeCopy.Execute(plan);
        }
        catch
        {
            if (preserveStepId is not null)
            {
                _steps.UpdateStatus(preserveStepId.Value, "Failed");
            }

            OperationFailureRecorder.MarkFailed(_transactions, _steps, transaction, copyStepId, _timeProvider);
            throw;
        }

        if (preserveStepId is not null)
        {
            _steps.UpdateStatus(preserveStepId.Value, "Completed");
            UpsertPreservedDestinationPayload(plan);
        }

        _steps.UpdateStatus(copyStepId, "Completed");
        AddUndoMetadata(plan);
        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Completed, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        return new SafeCopyOperationResult(transaction, plan);
    }

    public TransactionRecord Undo(SafeCopyPlan plan)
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
            "UndoCopy",
            "Pending",
            plan.DestinationPath,
            plan.DestinationExistedBefore ? plan.PreservedDestinationPayloadPath : null,
            plan.PreservedDestinationPayloadPath));

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undoing, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        _steps.UpdateStatus(stepId, "Started");

        try
        {
            _safeCopy.Undo(plan);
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

    private void UpsertPreservedDestinationPayload(SafeCopyPlan plan)
    {
        if (string.IsNullOrWhiteSpace(plan.PreservedDestinationPayloadPath))
        {
            throw new InvalidOperationException("Overwrite copy did not produce a preserved destination payload path.");
        }

        long bytes = GetPathBytes(plan.PreservedDestinationPayloadPath);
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

    private void AddUndoMetadata(SafeCopyPlan plan)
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
            plan.PreservedDestinationPayloadPath,
            true,
            plan.DestinationExistedBefore,
            null,
            plan.DestinationSnapshotAfterCopy?.Length,
            null,
            null,
            plan.DestinationSnapshotAfterCopy is null ? null : new DateTimeOffset(plan.DestinationSnapshotAfterCopy.LastWriteTimeUtc, TimeSpan.Zero),
            null,
            null,
            null,
            null,
            null,
            "Completed",
            null));
    }

    private static long GetPathBytes(string path)
    {
        if (File.Exists(path))
        {
            return new FileInfo(path).Length;
        }

        if (Directory.Exists(path))
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Sum(file => new FileInfo(file).Length);
        }

        return 0;
    }
}
