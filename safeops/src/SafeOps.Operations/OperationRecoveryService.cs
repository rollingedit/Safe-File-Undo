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
