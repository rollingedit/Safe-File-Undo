namespace SafeOps.FileSystem;

public sealed class SafeCopyService
{
    private readonly PayloadStoreManager _payloadStoreManager;

    public SafeCopyService(PayloadStoreManager payloadStoreManager)
    {
        _payloadStoreManager = payloadStoreManager;
    }

    public SafeCopyPlan Preflight(string sourcePath, string destinationPath)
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
        string? parent = Path.GetDirectoryName(fullDestination);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
        {
            throw new DirectoryNotFoundException($"Destination parent does not exist: {parent}");
        }

        bool destinationExists = File.Exists(fullDestination) || Directory.Exists(fullDestination);
        string? payloadPath = null;
        if (destinationExists)
        {
            PayloadStore store = _payloadStoreManager.SelectStore(fullDestination);
            payloadPath = store.CreatePayloadPath(Guid.NewGuid(), fullDestination);
        }

        return new SafeCopyPlan(
            Guid.NewGuid(),
            Path.GetFullPath(sourcePath),
            fullDestination,
            Directory.Exists(sourcePath),
            destinationExists,
            payloadPath,
            null);
    }

    public SafeCopyPlan Execute(SafeCopyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.DestinationExistedBefore)
        {
            if (string.IsNullOrWhiteSpace(plan.PreservedDestinationPayloadPath))
            {
                throw new InvalidOperationException("Overwrite copy requires a payload path.");
            }

            MoveExistingDestinationToPayload(plan.DestinationPath, plan.PreservedDestinationPayloadPath);
        }

        if (plan.IsDirectory)
        {
            CopyDirectory(plan.SourcePath, plan.DestinationPath);
            return plan;
        }

        File.Copy(plan.SourcePath, plan.DestinationPath, overwrite: false);
        return plan with { DestinationSnapshotAfterCopy = FileSnapshot.Capture(plan.DestinationPath) };
    }

    public void Undo(SafeCopyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.IsDirectory)
        {
            if (!Directory.Exists(plan.DestinationPath))
            {
                throw new DirectoryNotFoundException($"Undo blocked: copied directory is missing: {plan.DestinationPath}");
            }

            Directory.Delete(plan.DestinationPath, recursive: true);
        }
        else
        {
            if (!File.Exists(plan.DestinationPath))
            {
                throw new FileNotFoundException("Undo blocked: copied file is missing.", plan.DestinationPath);
            }

            if (plan.DestinationSnapshotAfterCopy is not null && !plan.DestinationSnapshotAfterCopy.Matches(plan.DestinationPath))
            {
                throw new IOException($"Undo blocked: destination changed after the Safe File Undo operation: {plan.DestinationPath}");
            }

            File.Delete(plan.DestinationPath);
        }

        if (plan.DestinationExistedBefore)
        {
            RestorePreservedDestination(plan);
        }
    }

    private static void MoveExistingDestinationToPayload(string destinationPath, string payloadPath)
    {
        if (File.Exists(destinationPath))
        {
            File.Move(destinationPath, payloadPath);
        }
        else if (Directory.Exists(destinationPath))
        {
            Directory.Move(destinationPath, payloadPath);
        }
        else
        {
            throw new FileNotFoundException("Expected destination to preserve before overwrite.", destinationPath);
        }
    }

    private static void RestorePreservedDestination(SafeCopyPlan plan)
    {
        if (string.IsNullOrWhiteSpace(plan.PreservedDestinationPayloadPath))
        {
            throw new InvalidOperationException("Overwrite undo requires a preserved payload path.");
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
