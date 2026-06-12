namespace SafeOps.FileSystem;

public sealed class SafeReplaceService
{
    private readonly SafeCopyService _copyService;

    public SafeReplaceService(PayloadStoreManager payloadStoreManager)
    {
        _copyService = new SafeCopyService(payloadStoreManager);
    }

    public SafeCopyPlan Preflight(string replacementPath, string destinationPath)
    {
        if (!File.Exists(destinationPath) && !Directory.Exists(destinationPath))
        {
            throw new FileNotFoundException("Replace requires an existing destination.", destinationPath);
        }

        return _copyService.Preflight(replacementPath, destinationPath);
    }

    public SafeCopyPlan Execute(SafeCopyPlan plan) => _copyService.Execute(plan);

    public void Undo(SafeCopyPlan plan) => _copyService.Undo(plan);
}
