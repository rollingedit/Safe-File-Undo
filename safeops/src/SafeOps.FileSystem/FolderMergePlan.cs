namespace SafeOps.FileSystem;

public sealed record FolderMergePlan(IReadOnlyList<FolderMergeItem> Items)
{
    public int Creates => Items.Count(item => item.Action is FolderMergeAction.CreateDirectory or FolderMergeAction.CopyFile);

    public int Overwrites => Items.Count(item => item.Action == FolderMergeAction.OverwriteFile);

    public int Skipped => Items.Count(item => item.Action == FolderMergeAction.SkipUnchangedFile);

    public int Unsupported => Items.Count(item => item.Action == FolderMergeAction.Unsupported);

    public bool SupportsExactUndo => Unsupported == 0;
}
