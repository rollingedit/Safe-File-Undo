using SafeOps.Core;

namespace SafeOps.Storage;

public interface ITransactionStepRepository
{
    void Add(TransactionStepRecord step);

    IReadOnlyList<TransactionStepRecord> List(Guid transactionId);

    void UpdateStatus(Guid stepId, string status);
}
