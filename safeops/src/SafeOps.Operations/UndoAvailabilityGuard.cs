using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Operations;

internal static class UndoAvailabilityGuard
{
    public static void EnsureUndoAvailable(TransactionRecord transaction, IReadOnlyList<PayloadRecord>? payloads = null)
    {
        if (transaction.UndoStatus != UndoStatus.Available)
        {
            throw new InvalidOperationException($"Undo is not available for this transaction: {transaction.UndoStatus}.");
        }

        if (payloads is null)
        {
            return;
        }

        PayloadRecord? unavailablePayload = payloads.FirstOrDefault(payload => payload.Status != "Active");
        if (unavailablePayload is not null)
        {
            throw new InvalidOperationException($"Undo payload is not available: {unavailablePayload.Status}.");
        }
    }
}
