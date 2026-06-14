using SafeOps.Core;

namespace SafeOps.Notifications;

public sealed class SafeOpsNotificationFactory
{
    public NotificationRequest OperationCompleted(TransactionRecord transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        List<NotificationAction> actions =
        [
            new NotificationAction(
                NotificationActionKind.View,
                "View",
                $"safefileundo://transaction/{transaction.Id:D}")
        ];

        if (transaction.UndoStatus == UndoStatus.Available)
        {
            actions.Insert(
                0,
                new NotificationAction(
                    NotificationActionKind.Undo,
                    "Undo",
                    $"safefileundo://undo/{transaction.Id:D}"));
        }

        return new NotificationRequest(
            "Safe File Undo operation completed",
            $"{transaction.OperationType} finished. Undo: {transaction.UndoStatus}.",
            actions);
    }
}
