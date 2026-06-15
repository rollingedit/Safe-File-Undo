using SafeOps.Core;

namespace SafeOps.Storage;

public sealed class RetentionManager
{
    private static readonly IReadOnlySet<string> PurgeableStatuses = new HashSet<string> { "Expired", "Purging" };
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

    public IReadOnlyList<Guid> ArmInactivePayloadGrace(
        TimeSpan grace,
        IReadOnlySet<Guid> protectedTransactionIds,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(protectedTransactionIds);
        if (grace < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(grace), "Inactive payload grace must not be negative.");
        }

        DateTimeOffset graceExpiresAt = nowUtc.Add(grace);
        var armed = new List<Guid>();
        foreach (PayloadRecord payload in _payloads.ListUnpinnedActiveByCreated())
        {
            if (protectedTransactionIds.Contains(payload.TransactionId))
            {
                continue;
            }

            if (payload.ExpiresAtUtc is not null && payload.ExpiresAtUtc <= graceExpiresAt)
            {
                continue;
            }

            _payloads.UpdateExpiration(payload.Id, graceExpiresAt);
            armed.Add(payload.Id);
        }

        return armed;
    }

    public IReadOnlyList<Guid> PurgeExpiredPayloadFiles()
    {
        IReadOnlyList<PayloadRecord> candidates = _payloads.ListByStatuses(PurgeableStatuses);
        var purged = new List<Guid>();
        foreach (PayloadRecord payload in candidates)
        {
            if (payload.Status == "Expired")
            {
                _payloads.UpdateStatus(payload.Id, "Purging");
            }

            DeletePayloadPath(payload.Path);
            _payloads.UpdateStatus(payload.Id, "Purged");
            purged.Add(payload.Id);
        }

        return purged;
    }

    public bool IsWithinQuota(long additionalBytes, RetentionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return _payloads.GetUnpinnedActiveBytes() + additionalBytes <= settings.PayloadQuotaBytes;
    }

    public IReadOnlyList<Guid> EnforcePayloadQuota(
        RetentionSettings settings,
        IReadOnlySet<Guid> protectedTransactionIds,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(protectedTransactionIds);
        if (settings.PayloadQuotaBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Payload quota must not be negative.");
        }

        long activeBytes = _payloads.GetUnpinnedActiveBytes();
        if (activeBytes <= settings.PayloadQuotaBytes)
        {
            return [];
        }

        var expired = new List<Guid>();
        foreach (PayloadRecord payload in _payloads.ListUnpinnedActiveByCreated())
        {
            if (activeBytes <= settings.PayloadQuotaBytes)
            {
                break;
            }

            if (protectedTransactionIds.Contains(payload.TransactionId))
            {
                continue;
            }

            _payloads.UpdateStatus(payload.Id, "Expired");
            _transactions.UpdateUndoStatus(payload.TransactionId, TransactionStatus.Expired, UndoStatus.Expired, nowUtc);
            activeBytes -= payload.Bytes;
            expired.Add(payload.Id);
        }

        return expired;
    }

    private static void DeletePayloadPath(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
            return;
        }

        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
