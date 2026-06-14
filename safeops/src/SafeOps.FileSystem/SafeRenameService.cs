namespace SafeOps.FileSystem;

public sealed class SafeRenameService
{
    private readonly SafeMoveService _moveService = new();

    public SafeMovePlan Preflight(string sourcePath, string newName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);

        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("New name contains invalid filename characters.", nameof(newName));
        }

        string? parent = Path.GetDirectoryName(Path.GetFullPath(sourcePath));
        if (string.IsNullOrWhiteSpace(parent))
        {
            throw new DirectoryNotFoundException("Safe File Undo could not determine the source parent directory.");
        }

        return _moveService.Preflight(sourcePath, Path.Combine(parent, newName));
    }

    public SafeMovePlan Execute(SafeMovePlan plan) => _moveService.Execute(plan);

    public void Undo(SafeMovePlan plan) => _moveService.Undo(plan);
}
