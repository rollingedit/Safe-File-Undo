using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Storage;

namespace SafeOps.Operations;

public sealed class OperationRecoveryService
{
    private static readonly IReadOnlySet<TransactionStatus> RecoverableStatuses = new HashSet<TransactionStatus>
    {
        TransactionStatus.Executing,
        TransactionStatus.Undoing,
        TransactionStatus.Recovering
    };

    private readonly ITransactionRepository _transactions;
    private readonly ITransactionStepRepository _steps;
    private readonly ITransactionItemRepository _items;
    private readonly IPayloadRepository? _payloads;
    private readonly TimeProvider _timeProvider;

    public OperationRecoveryService(
        ITransactionRepository transactions,
        ITransactionStepRepository steps,
        ITransactionItemRepository items,
        IPayloadRepository? payloads = null,
        TimeProvider? timeProvider = null)
    {
        _transactions = transactions;
        _steps = steps;
        _items = items;
        _payloads = payloads;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public IReadOnlyList<TransactionRecord> RecoverInterruptedTransactions()
    {
        var recovered = new List<TransactionRecord>();
        foreach (TransactionRecord transaction in _transactions.ListByStatuses(RecoverableStatuses))
        {
            TransactionRecord? recoveredTransaction = transaction.OperationType switch
            {
                OperationType.Copy => RecoverCopyTransaction(transaction),
                OperationType.Delete => RecoverDeleteTransaction(transaction),
                OperationType.FolderMerge => RecoverFolderMergeTransaction(transaction),
                OperationType.Move or OperationType.Rename => RecoverMoveLikeTransaction(transaction),
                OperationType.Replace => RecoverReplaceTransaction(transaction),
                _ => null
            };

            if (recoveredTransaction is not null)
            {
                recovered.Add(recoveredTransaction);
            }
        }

        return recovered;
    }

    public IReadOnlyList<TransactionRecord> RecoverMoveAndRenameTransactions()
    {
        var recovered = new List<TransactionRecord>();
        foreach (TransactionRecord transaction in _transactions.ListByStatuses(RecoverableStatuses))
        {
            if (transaction.OperationType is not (OperationType.Move or OperationType.Rename))
            {
                continue;
            }

            TransactionRecord? recoveredTransaction = RecoverMoveLikeTransaction(transaction);
            if (recoveredTransaction is not null)
            {
                recovered.Add(recoveredTransaction);
            }
        }

        return recovered;
    }

    private TransactionRecord? RecoverDeleteTransaction(TransactionRecord transaction)
    {
        if (_payloads is null)
        {
            return null;
        }

        IReadOnlyList<TransactionStepRecord> storedSteps = _steps.List(transaction.Id);
        TransactionStepRecord? startedStep = storedSteps.LastOrDefault(step => step.Status == "Started");
        if (startedStep is null)
        {
            return null;
        }

        return startedStep.StepType switch
        {
            "MoveToPayload" => RecoverCompletedDeleteExecution(transaction, startedStep),
            "RestoreFromPayload" => RecoverCompletedDeleteUndo(transaction, startedStep),
            _ => null
        };
    }

    private TransactionRecord? RecoverCompletedDeleteExecution(TransactionRecord transaction, TransactionStepRecord step)
    {
        if (string.IsNullOrWhiteSpace(step.FromPath) || string.IsNullOrWhiteSpace(step.PayloadPath))
        {
            return null;
        }

        if ((File.Exists(step.FromPath) || Directory.Exists(step.FromPath)) ||
            (!File.Exists(step.PayloadPath) && !Directory.Exists(step.PayloadPath)))
        {
            return null;
        }

        _steps.UpdateStatus(step.Id, "Completed");
        UpsertActivePayload(transaction.Id, step.PayloadPath);
        return CompleteRecoveredTransaction(transaction, TransactionStatus.Completed);
    }

    private TransactionRecord? RecoverCompletedDeleteUndo(TransactionRecord transaction, TransactionStepRecord step)
    {
        if (string.IsNullOrWhiteSpace(step.PayloadPath) || string.IsNullOrWhiteSpace(step.ToPath))
        {
            return null;
        }

        if ((File.Exists(step.PayloadPath) || Directory.Exists(step.PayloadPath)) ||
            (!File.Exists(step.ToPath) && !Directory.Exists(step.ToPath)))
        {
            return null;
        }

        _steps.UpdateStatus(step.Id, "Completed");
        foreach (PayloadRecord payload in _payloads!.ListByTransaction(transaction.Id))
        {
            _payloads.UpdateStatus(payload.Id, "Restored");
        }

        return CompleteRecoveredTransaction(transaction, TransactionStatus.Undone);
    }

    private TransactionRecord? RecoverMoveLikeTransaction(TransactionRecord transaction)
    {
        IReadOnlyList<TransactionStepRecord> storedSteps = _steps.List(transaction.Id);
        TransactionStepRecord? startedStep = storedSteps.LastOrDefault(step => step.Status == "Started");
        if (startedStep is null)
        {
            return null;
        }

        return startedStep.StepType switch
        {
            "Move" or "Rename" => RecoverCompletedMoveLikeExecution(transaction, startedStep),
            "UndoMove" or "UndoRename" => RecoverCompletedMoveLikeUndo(transaction, startedStep),
            _ => null
        };
    }

    private TransactionRecord? RecoverCopyTransaction(TransactionRecord transaction)
    {
        IReadOnlyList<TransactionStepRecord> storedSteps = _steps.List(transaction.Id);
        TransactionStepRecord? startedStep = storedSteps.LastOrDefault(step => step.Status == "Started");
        if (startedStep is null)
        {
            return null;
        }

        return startedStep.StepType switch
        {
            "Copy" => RecoverCompletedCopyExecution(transaction, startedStep, storedSteps),
            "UndoCopy" => RecoverCompletedCopyUndo(transaction, startedStep),
            _ => null
        };
    }

    private TransactionRecord? RecoverCompletedCopyExecution(
        TransactionRecord transaction,
        TransactionStepRecord step,
        IReadOnlyList<TransactionStepRecord> storedSteps)
    {
        if (string.IsNullOrWhiteSpace(step.FromPath) ||
            string.IsNullOrWhiteSpace(step.ToPath))
        {
            return null;
        }

        TransactionStepRecord? preserveStep = storedSteps.FirstOrDefault(stored => stored.StepType == "PreserveDestination");
        if (preserveStep is not null && _payloads is null)
        {
            return null;
        }

        if (preserveStep is not null && string.IsNullOrWhiteSpace(preserveStep.PayloadPath))
        {
            return null;
        }

        if ((!File.Exists(step.FromPath) && !Directory.Exists(step.FromPath)) ||
            (!File.Exists(step.ToPath) && !Directory.Exists(step.ToPath)))
        {
            return null;
        }

        if (preserveStep is not null &&
            !File.Exists(preserveStep.PayloadPath!) &&
            !Directory.Exists(preserveStep.PayloadPath!))
        {
            return null;
        }

        if (preserveStep is not null)
        {
            _steps.UpdateStatus(preserveStep.Id, "Completed");
            UpsertActivePayload(transaction.Id, preserveStep.PayloadPath!);
        }

        _steps.UpdateStatus(step.Id, "Completed");
        AddCopyItem(
            transaction.Id,
            step.FromPath,
            step.ToPath,
            destinationExistedBefore: preserveStep is not null,
            payloadPath: preserveStep?.PayloadPath);
        return CompleteRecoveredTransaction(transaction, TransactionStatus.Completed);
    }

    private TransactionRecord? RecoverCompletedCopyUndo(TransactionRecord transaction, TransactionStepRecord step)
    {
        if (!string.IsNullOrWhiteSpace(step.PayloadPath))
        {
            return RecoverCompletedPayloadBackedUndo(transaction, step);
        }

        if (string.IsNullOrWhiteSpace(step.FromPath) ||
            File.Exists(step.FromPath) ||
            Directory.Exists(step.FromPath))
        {
            return null;
        }

        _steps.UpdateStatus(step.Id, "Completed");
        return CompleteRecoveredTransaction(transaction, TransactionStatus.Undone);
    }

    private TransactionRecord? RecoverReplaceTransaction(TransactionRecord transaction)
    {
        if (_payloads is null)
        {
            return null;
        }

        IReadOnlyList<TransactionStepRecord> storedSteps = _steps.List(transaction.Id);
        TransactionStepRecord? startedStep = storedSteps.LastOrDefault(step => step.Status == "Started");
        if (startedStep is null)
        {
            return null;
        }

        return startedStep.StepType switch
        {
            "Replace" => RecoverCompletedReplaceExecution(transaction, startedStep, storedSteps),
            "UndoReplace" => RecoverCompletedPayloadBackedUndo(transaction, startedStep),
            _ => null
        };
    }

    private TransactionRecord? RecoverFolderMergeTransaction(TransactionRecord transaction)
    {
        if (_payloads is null)
        {
            return null;
        }

        TransactionItemRecord? root = _items.List(transaction.Id).SingleOrDefault(item => item.ItemKind == "FolderMergeRoot");
        if (root?.OriginalPath is null || root.CurrentPath is null)
        {
            return null;
        }

        IReadOnlyList<TransactionStepRecord> storedSteps = _steps.List(transaction.Id)
            .Where(step => step.StepType.StartsWith("FolderMerge:", StringComparison.Ordinal))
            .OrderBy(step => step.StepOrder)
            .ToArray();
        if (storedSteps.Count == 0 || storedSteps.Any(step => step.Status == "Failed"))
        {
            return null;
        }

        foreach (TransactionStepRecord step in storedSteps)
        {
            if (!TryParseFolderMergeStep(step, out FolderMergeAction action) ||
                string.IsNullOrWhiteSpace(step.FromPath) ||
                string.IsNullOrWhiteSpace(step.ToPath))
            {
                return null;
            }

            if (step.Status == "Pending")
            {
                if (!TryExecuteFolderMergeStep(action, step))
                {
                    return null;
                }

                _steps.UpdateStatus(step.Id, "Completed");
                AddFolderMergeStepMetadata(transaction.Id, action, step);
                continue;
            }

            if (step.Status == "Started")
            {
                if (!IsFolderMergeStepComplete(action, step))
                {
                    if (!TryExecuteFolderMergeStep(action, step))
                    {
                        return null;
                    }
                }

                _steps.UpdateStatus(step.Id, "Completed");
                AddFolderMergeStepMetadata(transaction.Id, action, step);
                continue;
            }

            if (step.Status == "Completed")
            {
                AddFolderMergeStepMetadata(transaction.Id, action, step);
                continue;
            }

            return null;
        }

        return CompleteRecoveredTransaction(transaction, TransactionStatus.Completed);
    }

    private TransactionRecord? RecoverCompletedReplaceExecution(
        TransactionRecord transaction,
        TransactionStepRecord step,
        IReadOnlyList<TransactionStepRecord> storedSteps)
    {
        TransactionStepRecord? preserveStep = storedSteps.FirstOrDefault(stored => stored.StepType == "PreserveDestination");
        if (preserveStep is null ||
            string.IsNullOrWhiteSpace(preserveStep.PayloadPath) ||
            string.IsNullOrWhiteSpace(step.FromPath) ||
            string.IsNullOrWhiteSpace(step.ToPath))
        {
            return null;
        }

        if ((!File.Exists(step.FromPath) && !Directory.Exists(step.FromPath)) ||
            (!File.Exists(step.ToPath) && !Directory.Exists(step.ToPath)) ||
            (!File.Exists(preserveStep.PayloadPath) && !Directory.Exists(preserveStep.PayloadPath)))
        {
            return null;
        }

        _steps.UpdateStatus(preserveStep.Id, "Completed");
        UpsertActivePayload(transaction.Id, preserveStep.PayloadPath);
        _steps.UpdateStatus(step.Id, "Completed");
        AddCopyItem(transaction.Id, step.FromPath, step.ToPath, destinationExistedBefore: true, payloadPath: preserveStep.PayloadPath);
        return CompleteRecoveredTransaction(transaction, TransactionStatus.Completed);
    }

    private TransactionRecord? RecoverCompletedPayloadBackedUndo(TransactionRecord transaction, TransactionStepRecord step)
    {
        if (_payloads is null ||
            string.IsNullOrWhiteSpace(step.PayloadPath) ||
            string.IsNullOrWhiteSpace(step.FromPath) ||
            File.Exists(step.PayloadPath) ||
            Directory.Exists(step.PayloadPath) ||
            (!File.Exists(step.FromPath) && !Directory.Exists(step.FromPath)))
        {
            return null;
        }

        _steps.UpdateStatus(step.Id, "Completed");
        foreach (PayloadRecord payload in _payloads.ListByTransaction(transaction.Id))
        {
            _payloads.UpdateStatus(payload.Id, "Restored");
        }

        return CompleteRecoveredTransaction(transaction, TransactionStatus.Undone);
    }

    private TransactionRecord? RecoverCompletedMoveLikeExecution(TransactionRecord transaction, TransactionStepRecord step)
    {
        if (string.IsNullOrWhiteSpace(step.FromPath) || string.IsNullOrWhiteSpace(step.ToPath))
        {
            return null;
        }

        if ((File.Exists(step.FromPath) || Directory.Exists(step.FromPath)) ||
            (!File.Exists(step.ToPath) && !Directory.Exists(step.ToPath)))
        {
            return null;
        }

        _steps.UpdateStatus(step.Id, "Completed");
        AddMoveLikeItem(transaction.Id, step.FromPath, step.ToPath);
        return CompleteRecoveredTransaction(transaction, TransactionStatus.Completed);
    }

    private TransactionRecord? RecoverCompletedMoveLikeUndo(TransactionRecord transaction, TransactionStepRecord step)
    {
        if (string.IsNullOrWhiteSpace(step.FromPath) || string.IsNullOrWhiteSpace(step.ToPath))
        {
            return null;
        }

        if ((File.Exists(step.FromPath) || Directory.Exists(step.FromPath)) ||
            (!File.Exists(step.ToPath) && !Directory.Exists(step.ToPath)))
        {
            return null;
        }

        _steps.UpdateStatus(step.Id, "Completed");
        return CompleteRecoveredTransaction(transaction, TransactionStatus.Undone);
    }

    private TransactionRecord CompleteRecoveredTransaction(TransactionRecord transaction, TransactionStatus terminalStatus)
    {
        TransactionRecord recovering = transaction.Status == TransactionStatus.Recovering
            ? transaction
            : TransactionStateMachine.Transition(transaction, TransactionStatus.Recovering, _timeProvider.GetUtcNow());
        _transactions.Upsert(recovering);

        TransactionRecord completed = TransactionStateMachine.Transition(recovering, terminalStatus, _timeProvider.GetUtcNow());
        _transactions.Upsert(completed);
        return completed;
    }

    private void AddMoveLikeItem(Guid transactionId, string sourcePath, string destinationPath)
    {
        if (_items.List(transactionId).Count > 0)
        {
            return;
        }

        bool isDirectory = Directory.Exists(destinationPath);
        FileSnapshot? snapshot = isDirectory ? null : FileSnapshot.Capture(destinationPath);
        _items.Add(new TransactionItemRecord(
            Guid.NewGuid(),
            transactionId,
            isDirectory ? "Directory" : "File",
            sourcePath,
            destinationPath,
            sourcePath,
            destinationPath,
            null,
            true,
            false,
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
            null));
    }

    private void AddCopyItem(
        Guid transactionId,
        string sourcePath,
        string destinationPath,
        bool destinationExistedBefore,
        string? payloadPath)
    {
        if (_items.List(transactionId).Count > 0)
        {
            return;
        }

        bool isDirectory = Directory.Exists(destinationPath);
        FileSnapshot? snapshot = isDirectory ? null : FileSnapshot.Capture(destinationPath);
        _items.Add(new TransactionItemRecord(
            Guid.NewGuid(),
            transactionId,
            isDirectory ? "Directory" : "File",
            sourcePath,
            destinationPath,
            sourcePath,
            destinationPath,
            payloadPath,
            true,
            destinationExistedBefore,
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
            null));
    }

    private void AddFolderMergeStepMetadata(Guid transactionId, FolderMergeAction action, TransactionStepRecord step)
    {
        if (_items.List(transactionId).Any(item =>
                item.ItemKind == $"FolderMerge:{action}" &&
                string.Equals(item.OriginalPath, step.FromPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.CurrentPath, step.ToPath, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        if (action == FolderMergeAction.OverwriteFile)
        {
            if (string.IsNullOrWhiteSpace(step.PayloadPath))
            {
                return;
            }

            UpsertActivePayload(transactionId, step.PayloadPath);
        }

        FileSnapshot? snapshot = action is FolderMergeAction.CopyFile or FolderMergeAction.OverwriteFile
            ? FileSnapshot.Capture(step.ToPath!)
            : null;
        _items.Add(new TransactionItemRecord(
            Guid.NewGuid(),
            transactionId,
            $"FolderMerge:{action}",
            step.FromPath,
            step.ToPath,
            step.FromPath,
            step.ToPath,
            step.PayloadPath,
            true,
            action == FolderMergeAction.OverwriteFile,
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
            null));
    }

    private static bool TryParseFolderMergeStep(TransactionStepRecord step, out FolderMergeAction action)
    {
        action = FolderMergeAction.Unsupported;
        const string prefix = "FolderMerge:";
        return step.StepType.StartsWith(prefix, StringComparison.Ordinal) &&
            Enum.TryParse(step.StepType[prefix.Length..], out action) &&
            action != FolderMergeAction.Unsupported &&
            action != FolderMergeAction.SkipUnchangedFile;
    }

    private static bool IsFolderMergeStepComplete(FolderMergeAction action, TransactionStepRecord step)
    {
        return action switch
        {
            FolderMergeAction.CreateDirectory => Directory.Exists(step.ToPath),
            FolderMergeAction.CopyFile => File.Exists(step.ToPath),
            FolderMergeAction.OverwriteFile => File.Exists(step.ToPath) &&
                !string.IsNullOrWhiteSpace(step.PayloadPath) &&
                File.Exists(step.PayloadPath),
            _ => false
        };
    }

    private static bool TryExecuteFolderMergeStep(FolderMergeAction action, TransactionStepRecord step)
    {
        if (string.IsNullOrWhiteSpace(step.FromPath) || string.IsNullOrWhiteSpace(step.ToPath))
        {
            return false;
        }

        switch (action)
        {
            case FolderMergeAction.CreateDirectory:
                Directory.CreateDirectory(step.ToPath);
                return true;
            case FolderMergeAction.CopyFile:
                if (!File.Exists(step.FromPath))
                {
                    return false;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(step.ToPath)!);
                if (!File.Exists(step.ToPath))
                {
                    File.Copy(step.FromPath, step.ToPath, overwrite: false);
                }

                return File.Exists(step.ToPath);
            case FolderMergeAction.OverwriteFile:
                if (string.IsNullOrWhiteSpace(step.PayloadPath) || !File.Exists(step.FromPath))
                {
                    return false;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(step.ToPath)!);
                if (!File.Exists(step.PayloadPath))
                {
                    if (!File.Exists(step.ToPath))
                    {
                        return false;
                    }

                    File.Move(step.ToPath, step.PayloadPath);
                }

                if (!File.Exists(step.ToPath))
                {
                    File.Copy(step.FromPath, step.ToPath, overwrite: false);
                }

                return File.Exists(step.ToPath) && File.Exists(step.PayloadPath);
            default:
                return false;
        }
    }

    private void UpsertActivePayload(Guid transactionId, string payloadPath)
    {
        if (_payloads!.ListByTransaction(transactionId).Any(payload =>
                string.Equals(payload.Path, payloadPath, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _payloads.Upsert(new PayloadRecord(
            Guid.NewGuid(),
            transactionId,
            payloadPath,
            GetPathBytes(payloadPath),
            _timeProvider.GetUtcNow(),
            _timeProvider.GetUtcNow().Add(RetentionSettings.Default.PayloadRetention),
            false,
            "Active"));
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
