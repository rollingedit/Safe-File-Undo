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
    private readonly TimeProvider _timeProvider;

    public OperationRecoveryService(
        ITransactionRepository transactions,
        ITransactionStepRepository steps,
        ITransactionItemRepository items,
        TimeProvider? timeProvider = null)
    {
        _transactions = transactions;
        _steps = steps;
        _items = items;
        _timeProvider = timeProvider ?? TimeProvider.System;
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
}
