using System.IO;

namespace SafeOps.FileSystem;

public static class PathClassifier
{
    public static PathSupportResult ClassifyForExactUndo(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return new PathSupportResult(
                PathSupportStatus.UnsupportedVirtualOrRelativePath,
                path,
                "SafeOps requires a fully qualified local filesystem path for exact undo.");
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return new PathSupportResult(
                PathSupportStatus.UnsupportedNetworkShare,
                path,
                "Network shares do not provide a local payload store SafeOps can control.");
        }

        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return new PathSupportResult(
                PathSupportStatus.UnsupportedMissingPath,
                path,
                "The selected path does not exist.");
        }

        string? root = Path.GetPathRoot(Path.GetFullPath(path));
        if (string.IsNullOrWhiteSpace(root))
        {
            return new PathSupportResult(
                PathSupportStatus.UnsupportedVirtualOrRelativePath,
                path,
                "SafeOps could not identify a local volume for this path.");
        }

        return new PathSupportResult(PathSupportStatus.SupportedExact, path, null);
    }
}
