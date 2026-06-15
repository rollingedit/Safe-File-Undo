using SafeOps.Core;

namespace SafeOps.Storage;

public interface IPayloadRepository
{
    void Upsert(PayloadRecord payload);

    PayloadRecord? Get(Guid id);

    IReadOnlyList<PayloadRecord> ListByTransaction(Guid transactionId);

    IReadOnlyList<PayloadRecord> ListPurgeCandidates(DateTimeOffset nowUtc);

    IReadOnlyList<PayloadRecord> ListByStatuses(IReadOnlySet<string> statuses);

    IReadOnlyList<PayloadRecord> ListUnpinnedActiveByCreated();

    long GetUnpinnedActiveBytes();

    void UpdateExpiration(Guid id, DateTimeOffset? expiresAtUtc);

    void UpdateStatus(Guid id, string status);
}
