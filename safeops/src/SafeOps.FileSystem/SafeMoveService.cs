namespace SafeOps.FileSystem;

public sealed class SafeMoveService
{
    public SafeMovePlan Preflight(string sourcePath, string destinationPath)
    {
        PathSupportResult sourceSupport = PathClassifier.ClassifyForExactUndo(sourcePath);
        if (!sourceSupport.SupportsExactUndo)
        {
            throw new NotSupportedException(sourceSupport.Reason);
        }

        if (string.IsNullOrWhiteSpace(destinationPath) || !Path.IsPathFullyQualified(destinationPath))
        {
            throw new NotSupportedException("SafeOps requires a fully qualified destination path for exact undo.");
        }

        string fullDestination = Path.GetFullPath(destinationPath);
        if (File.Exists(fullDestination) || Directory.Exists(fullDestination))
        {
            throw new IOException($"Destination already exists: {fullDestination}");
        }

        string? parent = Path.GetDirectoryName(fullDestination);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
        {
            throw new DirectoryNotFoundException($"Destination parent does not exist: {parent}");
        }

        return new SafeMovePlan(
            Guid.NewGuid(),
            Path.GetFullPath(sourcePath),
            fullDestination,
            Directory.Exists(sourcePath),
            null);
    }

    public SafeMovePlan Execute(SafeMovePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (File.Exists(plan.DestinationPath) || Directory.Exists(plan.DestinationPath))
        {
            throw new IOException($"Destination already exists: {plan.DestinationPath}");
        }

        if (plan.IsDirectory)
        {
            Directory.Move(plan.SourcePath, plan.DestinationPath);
            return plan;
        }

        File.Move(plan.SourcePath, plan.DestinationPath);
        return plan with { DestinationSnapshotAfterMove = FileSnapshot.Capture(plan.DestinationPath) };
    }

    public void Undo(SafeMovePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (File.Exists(plan.SourcePath) || Directory.Exists(plan.SourcePath))
        {
            throw new IOException($"Undo blocked: original source path is occupied: {plan.SourcePath}");
        }

        if (plan.IsDirectory)
        {
            if (!Directory.Exists(plan.DestinationPath))
            {
                throw new DirectoryNotFoundException($"Undo blocked: moved directory is missing: {plan.DestinationPath}");
            }

            Directory.Move(plan.DestinationPath, plan.SourcePath);
            return;
        }

        if (!File.Exists(plan.DestinationPath))
        {
            throw new FileNotFoundException("Undo blocked: moved file is missing.", plan.DestinationPath);
        }

        if (plan.DestinationSnapshotAfterMove is not null && !plan.DestinationSnapshotAfterMove.Matches(plan.DestinationPath))
        {
            throw new IOException($"Undo blocked: destination changed after the SafeOps operation: {plan.DestinationPath}");
        }

        File.Move(plan.DestinationPath, plan.SourcePath);
    }
}
