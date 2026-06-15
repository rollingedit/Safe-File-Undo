namespace SafeOps.FileSystem;

public sealed class FolderMergePlanner
{
    public FolderMergePlan Plan(string sourceDirectory, string destinationDirectory)
    {
        if (!Directory.Exists(sourceDirectory))
        {
            throw new DirectoryNotFoundException($"Source directory does not exist: {sourceDirectory}");
        }

        PathSupportResult sourceSupport = PathClassifier.ClassifyForExactUndo(sourceDirectory);
        if (!sourceSupport.SupportsExactUndo)
        {
            throw new NotSupportedException(sourceSupport.Reason);
        }

        if (string.IsNullOrWhiteSpace(destinationDirectory) || !Path.IsPathFullyQualified(destinationDirectory))
        {
            throw new NotSupportedException("Safe File Undo requires a fully qualified destination directory for exact folder merge.");
        }

        if (Directory.Exists(destinationDirectory))
        {
            PathSupportResult destinationSupport = PathClassifier.ClassifyForExactUndo(destinationDirectory);
            if (!destinationSupport.SupportsExactUndo)
            {
                throw new NotSupportedException(destinationSupport.Reason);
            }
        }

        string sourceRoot = Path.GetFullPath(sourceDirectory);
        string destinationRoot = Path.GetFullPath(destinationDirectory);
        var items = new List<FolderMergeItem>();
        var directoriesToVisit = new Queue<string>();
        directoriesToVisit.Enqueue(sourceRoot);

        while (directoriesToVisit.Count > 0)
        {
            string current = directoriesToVisit.Dequeue();
            foreach (string directory in Directory.EnumerateDirectories(current))
            {
                string destination = MapPath(sourceRoot, destinationRoot, directory);
                if (IsReparsePoint(directory))
                {
                    items.Add(new FolderMergeItem(
                        FolderMergeAction.Unsupported,
                        directory,
                        destination,
                        "Reparse points, symbolic links, and junctions require explicit link handling before Safe File Undo can guarantee exact undo."));
                    continue;
                }

                if (!Directory.Exists(destination))
                {
                    items.Add(new FolderMergeItem(FolderMergeAction.CreateDirectory, directory, destination, null));
                }

                directoriesToVisit.Enqueue(directory);
            }

            foreach (string file in Directory.EnumerateFiles(current))
            {
                string destination = MapPath(sourceRoot, destinationRoot, file);
                if (IsReparsePoint(file))
                {
                    items.Add(new FolderMergeItem(
                        FolderMergeAction.Unsupported,
                        file,
                        destination,
                        "Reparse points, symbolic links, and junctions require explicit link handling before Safe File Undo can guarantee exact undo."));
                }
                else if (Directory.Exists(destination))
                {
                    items.Add(new FolderMergeItem(FolderMergeAction.Unsupported, file, destination, "Destination path is a directory."));
                }
                else if (!File.Exists(destination))
                {
                    items.Add(new FolderMergeItem(FolderMergeAction.CopyFile, file, destination, null));
                }
                else if (FilesMatch(file, destination))
                {
                    items.Add(new FolderMergeItem(FolderMergeAction.SkipUnchangedFile, file, destination, null));
                }
                else
                {
                    items.Add(new FolderMergeItem(FolderMergeAction.OverwriteFile, file, destination, null));
                }
            }
        }

        return new FolderMergePlan(items);
    }

    private static string MapPath(string sourceRoot, string destinationRoot, string path)
    {
        string relative = Path.GetRelativePath(sourceRoot, path);
        return Path.Combine(destinationRoot, relative);
    }

    private static bool FilesMatch(string left, string right)
    {
        var leftInfo = new FileInfo(left);
        var rightInfo = new FileInfo(right);
        return leftInfo.Length == rightInfo.Length && File.ReadAllBytes(left).SequenceEqual(File.ReadAllBytes(right));
    }

    private static bool IsReparsePoint(string path)
    {
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }
}
