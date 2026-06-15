namespace SafeOps.FileSystem;

public sealed class PayloadStoreManager
{
    private readonly string _localAppDataRoot;
    private const string SidecarDirectoryName = ".safe-file-undo";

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

        string fullPath = Path.GetFullPath(sourcePath);
        string? sidecarParent = GetSidecarParent(fullPath);
        if (!string.IsNullOrWhiteSpace(sidecarParent))
        {
            string sidecarRoot = Path.Combine(sidecarParent, SidecarDirectoryName, "Payloads", GetVolumeKey(fullPath));
            if (TryCreateWritableStore(sidecarRoot, hideRoot: Path.Combine(sidecarParent, SidecarDirectoryName)))
            {
                return new PayloadStore(sidecarRoot);
            }
        }

        string fallbackRoot = Path.Combine(_localAppDataRoot, "Safe File Undo", "Payloads", GetVolumeKey(fullPath));
        Directory.CreateDirectory(fallbackRoot);
        EnsureWritable(fallbackRoot);
        return new PayloadStore(fallbackRoot);
    }

    private static string? GetSidecarParent(string fullPath)
    {
        if (File.Exists(fullPath))
        {
            return Path.GetDirectoryName(fullPath);
        }

        if (Directory.Exists(fullPath))
        {
            return Directory.GetParent(fullPath)?.FullName;
        }

        return Path.GetDirectoryName(fullPath);
    }

    private static bool TryCreateWritableStore(string root, string hideRoot)
    {
        try
        {
            Directory.CreateDirectory(root);
            HideDirectory(hideRoot);
            EnsureWritable(root);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static void HideDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.Hidden) == 0)
        {
            File.SetAttributes(path, attributes | FileAttributes.Hidden);
        }
    }

    private static void EnsureWritable(string root)
    {
        string probe = Path.Combine(root, $".probe-{Guid.NewGuid():N}");
        File.WriteAllText(probe, string.Empty);
        File.Delete(probe);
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
