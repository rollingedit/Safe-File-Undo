using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Storage;

namespace SafeOps.Operations;

public sealed class FolderMergeOperationRunner
{
    private readonly FolderMergePlanner _planner;
    private readonly PayloadStoreManager _payloadStoreManager;
    private readonly ITransactionRepository _transactions;
    private readonly ITransactionStepRepository _steps;
    private readonly IPayloadRepository _payloads;
    private readonly ITransactionItemRepository? _items;
    private readonly TimeProvider _timeProvider;
    private readonly RetentionSettings _retentionSettings;

    public FolderMergeOperationRunner(
        FolderMergePlanner planner,
        PayloadStoreManager payloadStoreManager,
        ITransactionRepository transactions,
        ITransactionStepRepository steps,
        IPayloadRepository payloads,
        ITransactionItemRepository? items = null,
        TimeProvider? timeProvider = null,
        RetentionSettings? retentionSettings = null)
    {
        _planner = planner;
        _payloadStoreManager = payloadStoreManager;
        _transactions = transactions;
        _steps = steps;
        _payloads = payloads;
        _items = items;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _retentionSettings = retentionSettings ?? RetentionSettings.Default;
    }

    public FolderMergeOperationResult Run(string sourceDirectory, string destinationDirectory)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        FolderMergePlan mergePlan = _planner.Plan(sourceDirectory, destinationDirectory);
        Guid transactionId = Guid.NewGuid();
        var transaction = new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.FolderMerge,
            TransactionStatus.Preflighted,
            UndoStatus.UnavailableUnsupported,
            $$"""{"text":"Merge {{EscapeJson(Path.GetFullPath(sourceDirectory))}} into {{EscapeJson(Path.GetFullPath(destinationDirectory))}}","creates":{{mergePlan.Creates}},"overwrites":{{mergePlan.Overwrites}},"skipped":{{mergePlan.Skipped}},"unsupported":{{mergePlan.Unsupported}}}""");
        _transactions.Upsert(transaction);

        if (!mergePlan.SupportsExactUndo)
        {
            transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.NonReversible, _timeProvider.GetUtcNow());
            _transactions.Upsert(transaction);
            throw new NotSupportedException("Folder merge cannot be exact because one or more planned items are unsupported.");
        }

        long overwriteBytes = mergePlan.Items
            .Where(item => item.Action == FolderMergeAction.OverwriteFile)
            .Sum(item => new FileInfo(item.DestinationPath).Length);
        if (!new RetentionManager(_payloads, _transactions).IsWithinQuota(overwriteBytes, _retentionSettings))
        {
            transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.NonReversible, _timeProvider.GetUtcNow());
            _transactions.Upsert(transaction);
            throw new InvalidOperationException("Safe File Undo cannot preserve overwritten folder-merge items because the payload quota would be exceeded.");
        }

        FolderMergeOperationPlan operationPlan = CreateOperationPlan(
            transactionId,
            Path.GetFullPath(sourceDirectory),
            Path.GetFullPath(destinationDirectory),
            mergePlan);
        AddRootMetadata(operationPlan);
        var completedItems = new List<FolderMergeOperationItem>();

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Executing, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);

        var stepIds = new Dictionary<FolderMergeOperationItem, Guid>();
        int order = 1;
        foreach (FolderMergeOperationItem operationItem in operationPlan.Items)
        {
            if (operationItem.Item.Action == FolderMergeAction.SkipUnchangedFile)
            {
                continue;
            }

            Guid stepId = Guid.NewGuid();
            stepIds.Add(operationItem, stepId);
            _steps.Add(new TransactionStepRecord(
                stepId,
                transactionId,
                order++,
                $"FolderMerge:{operationItem.Item.Action}",
                "Pending",
                operationItem.Item.SourcePath,
                operationItem.Item.DestinationPath,
                operationItem.PreservedDestinationPayloadPath));
        }

        var startedSteps = new List<Guid>();
        try
        {
            foreach (FolderMergeOperationItem operationItem in operationPlan.Items)
            {
                if (operationItem.Item.Action == FolderMergeAction.SkipUnchangedFile)
                {
                    continue;
                }

                Guid stepId = stepIds[operationItem];
                _steps.UpdateStatus(stepId, "Started");
                startedSteps.Add(stepId);

                FolderMergeOperationItem completedItem = ExecuteItem(operationItem);
                completedItems.Add(completedItem);

                _steps.UpdateStatus(stepId, "Completed");
            }
        }
        catch
        {
            foreach (Guid stepId in startedSteps)
            {
                _steps.UpdateStatus(stepId, "Failed");
            }

            transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Failed, _timeProvider.GetUtcNow());
            _transactions.Upsert(transaction);
            throw;
        }

        operationPlan = operationPlan with
        {
            Items = operationPlan.Items
                .Select(item => completedItems.FirstOrDefault(completed => completed.Item == item.Item) ?? item)
                .ToArray()
        };

        foreach (FolderMergeOperationItem operationItem in operationPlan.Items.Where(item => item.PreservedDestinationPayloadPath is not null))
        {
            _payloads.Upsert(new PayloadRecord(
                Guid.NewGuid(),
                transactionId,
                operationItem.PreservedDestinationPayloadPath!,
                new FileInfo(operationItem.PreservedDestinationPayloadPath!).Length,
                _timeProvider.GetUtcNow(),
                _timeProvider.GetUtcNow().Add(_retentionSettings.PayloadRetention),
                false,
                "Active"));
        }

        AddUndoMetadata(operationPlan);
        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Completed, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        return new FolderMergeOperationResult(transaction, operationPlan);
    }

    public TransactionRecord Undo(FolderMergeOperationPlan plan)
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
            "UndoFolderMerge",
            "Pending",
            plan.DestinationDirectory,
            plan.SourceDirectory,
            null));
        IReadOnlyList<(FolderMergeOperationItem Item, Guid StepId)> undoSteps = AddUndoItemSteps(plan);

        transaction = TransactionStateMachine.Transition(transaction, TransactionStatus.Undoing, _timeProvider.GetUtcNow());
        _transactions.Upsert(transaction);
        _steps.UpdateStatus(stepId, "Started");

        Guid failedStepId = stepId;
        try
        {
            foreach ((FolderMergeOperationItem item, Guid undoStepId) in undoSteps)
            {
                failedStepId = undoStepId;
                _steps.UpdateStatus(undoStepId, "Started");
                UndoItem(item);
                _steps.UpdateStatus(undoStepId, "Completed");
                failedStepId = stepId;
            }
        }
        catch
        {
            OperationFailureRecorder.MarkFailed(_transactions, _steps, transaction, failedStepId, _timeProvider);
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

    private IReadOnlyList<(FolderMergeOperationItem Item, Guid StepId)> AddUndoItemSteps(FolderMergeOperationPlan plan)
    {
        var undoSteps = new List<(FolderMergeOperationItem Item, Guid StepId)>();
        int order = _steps.List(plan.TransactionId).Count + 1;
        foreach (FolderMergeOperationItem operationItem in plan.Items
                     .Where(item => item.Item.Action != FolderMergeAction.SkipUnchangedFile)
                     .Reverse())
        {
            Guid stepId = Guid.NewGuid();
            _steps.Add(new TransactionStepRecord(
                stepId,
                plan.TransactionId,
                order++,
                $"UndoFolderMerge:{operationItem.Item.Action}",
                "Pending",
                operationItem.Item.DestinationPath,
                operationItem.Item.SourcePath,
                operationItem.PreservedDestinationPayloadPath));
            undoSteps.Add((operationItem, stepId));
        }

        return undoSteps;
    }

    private FolderMergeOperationPlan CreateOperationPlan(Guid transactionId, string sourceDirectory, string destinationDirectory, FolderMergePlan mergePlan)
    {
        var reservedPayloadPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<FolderMergeOperationItem>();
        foreach (FolderMergeItem item in mergePlan.Items)
        {
            string? payloadPath = null;
            if (item.Action == FolderMergeAction.OverwriteFile)
            {
                PayloadStore store = _payloadStoreManager.SelectStore(item.DestinationPath);
                payloadPath = store.CreatePayloadPath(transactionId, item.DestinationPath);
                while (!reservedPayloadPaths.Add(payloadPath))
                {
                    payloadPath = Path.Combine(
                        Path.GetDirectoryName(payloadPath)!,
                        $"{Path.GetFileNameWithoutExtension(payloadPath)}-{Guid.NewGuid():N}{Path.GetExtension(payloadPath)}");
                }
            }

            items.Add(new FolderMergeOperationItem(item, payloadPath, null));
        }

        return new FolderMergeOperationPlan(transactionId, sourceDirectory, destinationDirectory, items);
    }

    private static FolderMergeOperationItem ExecuteItem(FolderMergeOperationItem operationItem)
    {
        FolderMergeItem item = operationItem.Item;
        switch (item.Action)
        {
            case FolderMergeAction.CreateDirectory:
                Directory.CreateDirectory(item.DestinationPath);
                return operationItem;
            case FolderMergeAction.CopyFile:
                Directory.CreateDirectory(Path.GetDirectoryName(item.DestinationPath)!);
                File.Copy(item.SourcePath, item.DestinationPath, overwrite: false);
                return operationItem with { DestinationSnapshotAfterMerge = FileSnapshot.Capture(item.DestinationPath) };
            case FolderMergeAction.OverwriteFile:
                if (string.IsNullOrWhiteSpace(operationItem.PreservedDestinationPayloadPath))
                {
                    throw new InvalidOperationException("Folder merge overwrite requires a preserved destination payload path.");
                }

                File.Move(item.DestinationPath, operationItem.PreservedDestinationPayloadPath);
                File.Copy(item.SourcePath, item.DestinationPath, overwrite: false);
                return operationItem with { DestinationSnapshotAfterMerge = FileSnapshot.Capture(item.DestinationPath) };
            case FolderMergeAction.SkipUnchangedFile:
                return operationItem;
            case FolderMergeAction.Unsupported:
                throw new NotSupportedException(item.Reason);
            default:
                throw new ArgumentOutOfRangeException(nameof(operationItem));
        }
    }

    private static void UndoItem(FolderMergeOperationItem operationItem)
    {
        FolderMergeItem item = operationItem.Item;
        switch (item.Action)
        {
            case FolderMergeAction.CreateDirectory:
                if (Directory.Exists(item.DestinationPath) && !Directory.EnumerateFileSystemEntries(item.DestinationPath).Any())
                {
                    Directory.Delete(item.DestinationPath);
                }

                break;
            case FolderMergeAction.CopyFile:
                if (!File.Exists(item.DestinationPath))
                {
                    throw new FileNotFoundException("Undo blocked: copied folder-merge file is missing.", item.DestinationPath);
                }

                if (operationItem.DestinationSnapshotAfterMerge is not null && !operationItem.DestinationSnapshotAfterMerge.Matches(item.DestinationPath))
                {
                    throw new IOException($"Undo blocked: copied folder-merge file changed after the Safe File Undo operation: {item.DestinationPath}");
                }

                File.Delete(item.DestinationPath);
                break;
            case FolderMergeAction.OverwriteFile:
                if (string.IsNullOrWhiteSpace(operationItem.PreservedDestinationPayloadPath))
                {
                    throw new InvalidOperationException("Folder merge overwrite undo requires a preserved destination payload path.");
                }

                if (!File.Exists(item.DestinationPath))
                {
                    throw new FileNotFoundException("Undo blocked: overwritten folder-merge file is missing.", item.DestinationPath);
                }

                if (!File.Exists(operationItem.PreservedDestinationPayloadPath))
                {
                    throw new FileNotFoundException("Undo expired or unavailable: preserved folder-merge payload is missing.", operationItem.PreservedDestinationPayloadPath);
                }

                if (operationItem.DestinationSnapshotAfterMerge is not null && !operationItem.DestinationSnapshotAfterMerge.Matches(item.DestinationPath))
                {
                    throw new IOException($"Undo blocked: overwritten folder-merge file changed after the Safe File Undo operation: {item.DestinationPath}");
                }

                File.Delete(item.DestinationPath);
                File.Move(operationItem.PreservedDestinationPayloadPath, item.DestinationPath);
                break;
            case FolderMergeAction.SkipUnchangedFile:
                break;
            case FolderMergeAction.Unsupported:
                throw new NotSupportedException(item.Reason);
            default:
                throw new ArgumentOutOfRangeException(nameof(operationItem));
        }
    }

    private static string EscapeJson(string value)
    {
        return value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
    }

    private void AddUndoMetadata(FolderMergeOperationPlan plan)
    {
        if (_items is null)
        {
            return;
        }

        foreach (FolderMergeOperationItem operationItem in plan.Items.Where(item => item.Item.Action != FolderMergeAction.SkipUnchangedFile))
        {
            FileSnapshot? snapshot = operationItem.DestinationSnapshotAfterMerge;
            _items.Add(new TransactionItemRecord(
                Guid.NewGuid(),
                plan.TransactionId,
                $"FolderMerge:{operationItem.Item.Action}",
                operationItem.Item.SourcePath,
                operationItem.Item.DestinationPath,
                operationItem.Item.SourcePath,
                operationItem.Item.DestinationPath,
                operationItem.PreservedDestinationPayloadPath,
                true,
                operationItem.Item.Action == FolderMergeAction.OverwriteFile,
                null,
                snapshot?.Length,
                null,
                null,
                snapshot is null ? null : new DateTimeOffset(snapshot.LastWriteTimeUtc, TimeSpan.Zero),
                null,
                null,
                null,
                null,
                null,
                "Completed",
                operationItem.Item.Reason));
        }
    }

    private void AddRootMetadata(FolderMergeOperationPlan plan)
    {
        if (_items is null)
        {
            return;
        }

        if (_items.List(plan.TransactionId).Any(item => item.ItemKind == "FolderMergeRoot"))
        {
            return;
        }

        _items.Add(new TransactionItemRecord(
            Guid.NewGuid(),
            plan.TransactionId,
            "FolderMergeRoot",
            plan.SourceDirectory,
            plan.DestinationDirectory,
            plan.SourceDirectory,
            plan.DestinationDirectory,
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
}
