namespace SafeOps.FileSystem;

public sealed class PayloadStoreManager
{
    private readonly string _localAppDataRoot;

    public PayloadStoreManager(string localAppDataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localAppDataRoot);
        _localAppDataRoot = localAppDataRoot;
    }

    public PayloadStore SelectStore(string sourcePath)
    {
        PathSupportResult support = PathClassifier.ClassifyForExactUndo(sourcePath);
        if (!support.SupportsExactUndo)
        {
            throw new NotSupportedException(support.Reason);
        }

        string root = Path.Combine(_localAppDataRoot, "SafeOps", "Payloads", GetVolumeKey(sourcePath));
        Directory.CreateDirectory(root);
        return new PayloadStore(root);
    }

    private static string GetVolumeKey(string sourcePath)
    {
        string fullPath = Path.GetFullPath(sourcePath);
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            return "unknown-volume";
        }

        return root
            .Replace(Path.DirectorySeparatorChar, '_')
            .Replace(Path.AltDirectorySeparatorChar, '_')
            .Replace(':', '_')
            .Trim('_');
    }
}
