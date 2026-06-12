using SafeOps.Core;

namespace SafeOps.Storage;

public interface ITransactionRepository
{
    void Upsert(TransactionRecord transaction);

    TransactionRecord? Get(Guid id);

    void UpdateUndoStatus(Guid id, TransactionStatus transactionStatus, UndoStatus undoStatus, DateTimeOffset updatedAtUtc);

    IReadOnlyList<TransactionRecord> ListByStatuses(IReadOnlySet<TransactionStatus> statuses);

    IReadOnlyList<TransactionRecord> ListRecent(int limit);

    void SetPinned(Guid id, bool pinned);

    bool IsPinned(Guid id);
}
