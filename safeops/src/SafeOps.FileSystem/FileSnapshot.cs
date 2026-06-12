namespace SafeOps.FileSystem;

public sealed record FileSnapshot(long Length, DateTime LastWriteTimeUtc)
{
    public static FileSnapshot Capture(string path)
    {
        var info = new FileInfo(path);
        return new FileSnapshot(info.Length, info.LastWriteTimeUtc);
    }

    public bool Matches(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length == Length && info.LastWriteTimeUtc == LastWriteTimeUtc;
    }
}
