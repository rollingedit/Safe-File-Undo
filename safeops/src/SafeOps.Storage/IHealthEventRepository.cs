using SafeOps.Core;

namespace SafeOps.Storage;

public interface IHealthEventRepository
{
    void Add(HealthEventRecord healthEvent);

    IReadOnlyList<HealthEventRecord> ListRecent(int limit);
}
