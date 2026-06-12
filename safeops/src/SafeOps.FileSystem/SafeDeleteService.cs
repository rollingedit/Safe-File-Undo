namespace SafeOps.FileSystem;

public sealed class SafeDeleteService
{
    private readonly PayloadStoreManager _payloadStoreManager;

    public SafeDeleteService(PayloadStoreManager payloadStoreManager)
    {
        _payloadStoreManager = payloadStoreManager;
    }

    public SafeDeletePlan Preflight(string path)
    {
        PathSupportResult support = PathClassifier.ClassifyForExactUndo(path);
        if (!support.SupportsExactUndo)
        {
            throw new NotSupportedException(support.Reason);
        }

        Guid transactionId = Guid.NewGuid();
        PayloadStore store = _payloadStoreManager.SelectStore(path);
        bool isDirectory = Directory.Exists(path);
        long bytes = isDirectory ? GetDirectoryBytes(path) : new FileInfo(path).Length;

        return new SafeDeletePlan(
            transactionId,
            Path.GetFullPath(path),
            store.CreatePayloadPath(transactionId, path),
            isDirectory,
            bytes);
    }

    public void Execute(SafeDeletePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (File.Exists(plan.PayloadPath) || Directory.Exists(plan.PayloadPath))
        {
            throw new IOException($"Payload path already exists: {plan.PayloadPath}");
        }

        if (plan.IsDirectory)
        {
            Directory.Move(plan.OriginalPath, plan.PayloadPath);
        }
        else
        {
            File.Move(plan.OriginalPath, plan.PayloadPath);
        }
    }

    public void Undo(SafeDeletePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (File.Exists(plan.OriginalPath) || Directory.Exists(plan.OriginalPath))
        {
            throw new IOException($"Undo blocked: original path is occupied: {plan.OriginalPath}");
        }

        if (plan.IsDirectory)
        {
            if (!Directory.Exists(plan.PayloadPath))
            {
                throw new FileNotFoundException("Undo expired or unavailable: payload directory is missing.", plan.PayloadPath);
            }

            Directory.Move(plan.PayloadPath, plan.OriginalPath);
        }
        else
        {
            if (!File.Exists(plan.PayloadPath))
            {
                throw new FileNotFoundException("Undo expired or unavailable: payload file is missing.", plan.PayloadPath);
            }

            File.Move(plan.PayloadPath, plan.OriginalPath);
        }
    }

    private static long GetDirectoryBytes(string directory)
    {
        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Sum(path => new FileInfo(path).Length);
    }
}
