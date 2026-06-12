using SafeOps.Core;

namespace SafeOps.Storage;

public sealed class RetentionManager
{
    private readonly IPayloadRepository _payloads;
    private readonly ITransactionRepository _transactions;

    public RetentionManager(IPayloadRepository payloads, ITransactionRepository transactions)
    {
        _payloads = payloads;
        _transactions = transactions;
    }

    public IReadOnlyList<Guid> ExpireDuePayloads(DateTimeOffset nowUtc)
    {
        IReadOnlyList<PayloadRecord> candidates = _payloads.ListPurgeCandidates(nowUtc);
        foreach (PayloadRecord payload in candidates)
        {
            _payloads.UpdateStatus(payload.Id, "Expired");
            _transactions.UpdateUndoStatus(payload.TransactionId, TransactionStatus.Expired, UndoStatus.Expired, nowUtc);
        }

        return candidates.Select(payload => payload.Id).ToArray();
    }

    public bool IsWithinQuota(long additionalBytes, RetentionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return _payloads.GetUnpinnedActiveBytes() + additionalBytes <= settings.PayloadQuotaBytes;
    }
}
