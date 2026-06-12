using SafeOps.Core;

namespace SafeOps.Storage;

public interface ITransactionItemRepository
{
    void Add(TransactionItemRecord item);

    IReadOnlyList<TransactionItemRecord> List(Guid transactionId);
}
