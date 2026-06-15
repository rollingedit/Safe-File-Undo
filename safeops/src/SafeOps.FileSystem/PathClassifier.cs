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
                "Safe File Undo requires a fully qualified local filesystem path for exact undo.");
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return new PathSupportResult(
                PathSupportStatus.UnsupportedNetworkShare,
                path,
                "Network shares do not provide a local payload store Safe File Undo can control.");
        }

        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("::", StringComparison.OrdinalIgnoreCase))
        {
            return new PathSupportResult(
                PathSupportStatus.UnsupportedVirtualOrRelativePath,
                path,
                "Shell virtual folders are not local filesystem paths Safe File Undo can own.");
        }

        if (LooksLikeZipVirtualPath(path))
        {
            return new PathSupportResult(
                PathSupportStatus.UnsupportedZipVirtualFolder,
                path,
                "ZIP folder contents are virtual shell items and cannot be restored with exact local filesystem undo.");
        }

        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return new PathSupportResult(
                PathSupportStatus.UnsupportedMissingPath,
                path,
                "The selected path does not exist.");
        }

        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.Offline) != 0)
        {
            return new PathSupportResult(
                PathSupportStatus.UnsupportedCloudPlaceholder,
                path,
                "Offline cloud placeholders must be available locally before Safe File Undo can create exact undo data.");
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            return new PathSupportResult(
                PathSupportStatus.UnsupportedReparsePoint,
                path,
                "Reparse points, symbolic links, and junctions require explicit link handling before Safe File Undo can guarantee exact undo.");
        }

        string? root = Path.GetPathRoot(Path.GetFullPath(path));
        if (string.IsNullOrWhiteSpace(root))
        {
            return new PathSupportResult(
                PathSupportStatus.UnsupportedVirtualOrRelativePath,
                path,
                "Safe File Undo could not identify a local volume for this path.");
        }

        return new PathSupportResult(PathSupportStatus.SupportedExact, path, null);
    }

    private static bool LooksLikeZipVirtualPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string[] parts = fullPath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (int index = 0; index < parts.Length - 1; index++)
        {
            if (parts[index].EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
