namespace SafeOps.FileSystem;

public enum FolderMergeAction
{
    CreateDirectory,
    CopyFile,
    OverwriteFile,
    SkipUnchangedFile,
    Unsupported
}
