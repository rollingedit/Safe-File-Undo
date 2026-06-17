namespace SafeOps.FileSystem;

public sealed class SafeMoveService
{
    private readonly PayloadStoreManager? _payloadStoreManager;

    public SafeMoveService()
    {
    }

    public SafeMoveService(PayloadStoreManager payloadStoreManager)
    {
        _payloadStoreManager = payloadStoreManager;
    }

    public SafeMovePlan Preflight(string sourcePath, string destinationPath)
    {
        PathSupportResult sourceSupport = PathClassifier.ClassifyForExactUndo(sourcePath);
        if (!sourceSupport.SupportsExactUndo)
        {
            throw new NotSupportedException(sourceSupport.Reason);
        }

        if (string.IsNullOrWhiteSpace(destinationPath) || !Path.IsPathFullyQualified(destinationPath))
        {
            throw new NotSupportedException("Safe File Undo requires a fully qualified destination path for exact undo.");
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
            null,
            false,
            null);
    }

    public SafeMovePlan PreflightOverwrite(string sourcePath, string destinationPath)
    {
        if (_payloadStoreManager is null)
        {
            throw new InvalidOperationException("Move overwrite requires a payload store manager.");
        }

        PathSupportResult sourceSupport = PathClassifier.ClassifyForExactUndo(sourcePath);
        if (!sourceSupport.SupportsExactUndo)
        {
            throw new NotSupportedException(sourceSupport.Reason);
        }

        if (!File.Exists(destinationPath) && !Directory.Exists(destinationPath))
        {
            throw new FileNotFoundException("Move overwrite requires an existing destination.", destinationPath);
        }

        string fullDestination = Path.GetFullPath(destinationPath);
        PayloadStore store = _payloadStoreManager.SelectStore(fullDestination);
        Guid transactionId = Guid.NewGuid();

        return new SafeMovePlan(
            transactionId,
            Path.GetFullPath(sourcePath),
            fullDestination,
            Directory.Exists(sourcePath),
            null,
            true,
            store.CreatePayloadPath(transactionId, fullDestination));
    }

    public SafeMovePlan Execute(SafeMovePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (!plan.DestinationExistedBefore && (File.Exists(plan.DestinationPath) || Directory.Exists(plan.DestinationPath)))
        {
            throw new IOException($"Destination already exists: {plan.DestinationPath}");
        }

        if (plan.DestinationExistedBefore)
        {
            MoveExistingDestinationToPayload(plan);
        }

        if (plan.IsDirectory)
        {
            MoveDirectory(plan.SourcePath, plan.DestinationPath);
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

            MoveDirectory(plan.DestinationPath, plan.SourcePath);
            RestorePreservedDestination(plan);
            return;
        }

        if (!File.Exists(plan.DestinationPath))
        {
            throw new FileNotFoundException("Undo blocked: moved file is missing.", plan.DestinationPath);
        }

        if (plan.DestinationSnapshotAfterMove is not null && !plan.DestinationSnapshotAfterMove.Matches(plan.DestinationPath))
        {
            throw new IOException($"Undo blocked: destination changed after the Safe File Undo operation: {plan.DestinationPath}");
        }

        File.Move(plan.DestinationPath, plan.SourcePath);
        RestorePreservedDestination(plan);
    }

    private static void MoveExistingDestinationToPayload(SafeMovePlan plan)
    {
        if (string.IsNullOrWhiteSpace(plan.PreservedDestinationPayloadPath))
        {
            throw new InvalidOperationException("Move overwrite requires a preserved destination payload path.");
        }

        if (File.Exists(plan.DestinationPath))
        {
            File.Move(plan.DestinationPath, plan.PreservedDestinationPayloadPath);
        }
        else if (Directory.Exists(plan.DestinationPath))
        {
            Directory.Move(plan.DestinationPath, plan.PreservedDestinationPayloadPath);
        }
        else
        {
            throw new FileNotFoundException("Expected destination to preserve before move overwrite.", plan.DestinationPath);
        }
    }

    private static void RestorePreservedDestination(SafeMovePlan plan)
    {
        if (!plan.DestinationExistedBefore)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(plan.PreservedDestinationPayloadPath))
        {
            throw new InvalidOperationException("Move overwrite undo requires a preserved destination payload path.");
        }

        if (File.Exists(plan.PreservedDestinationPayloadPath))
        {
            File.Move(plan.PreservedDestinationPayloadPath, plan.DestinationPath);
        }
        else if (Directory.Exists(plan.PreservedDestinationPayloadPath))
        {
            Directory.Move(plan.PreservedDestinationPayloadPath, plan.DestinationPath);
        }
        else
        {
            throw new FileNotFoundException("Undo expired or unavailable: preserved destination payload is missing.", plan.PreservedDestinationPayloadPath);
        }
    }

    private static void MoveDirectory(string sourcePath, string destinationPath)
    {
        if (RootsMatch(sourcePath, destinationPath))
        {
            Directory.Move(sourcePath, destinationPath);
            return;
        }

        CopyDirectory(sourcePath, destinationPath);
        Directory.Delete(sourcePath, recursive: true);
    }

    private static bool RootsMatch(string sourcePath, string destinationPath)
    {
        return string.Equals(
            Path.GetPathRoot(Path.GetFullPath(sourcePath)),
            Path.GetPathRoot(Path.GetFullPath(destinationPath)),
            StringComparison.OrdinalIgnoreCase);
    }

    private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);

        foreach (string file in Directory.EnumerateFiles(sourceDirectory))
        {
            File.Copy(file, Path.Combine(destinationDirectory, Path.GetFileName(file)), overwrite: false);
        }

        foreach (string directory in Directory.EnumerateDirectories(sourceDirectory))
        {
            CopyDirectory(directory, Path.Combine(destinationDirectory, Path.GetFileName(directory)));
        }
    }
}
