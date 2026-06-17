using SafeOps.FileSystem;

namespace SafeOps.FileSystem.Tests;

public sealed class SafeMoveServiceTests
{
    [Fact]
    public void Execute_MovesFile_AndUndoRestoresOriginalPath()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "move bytes");
        var service = new SafeMoveService();

        SafeMovePlan plan = service.Execute(service.Preflight(source, destination));
        service.Undo(plan);

        Assert.True(File.Exists(source));
        Assert.False(File.Exists(destination));
        Assert.Equal("move bytes", File.ReadAllText(source));
    }

    [Fact]
    public void Execute_MovesFolder_AndUndoRestoresTree()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "file.txt"), "tree");
        var service = new SafeMoveService();

        SafeMovePlan plan = service.Execute(service.Preflight(source, destination));
        service.Undo(plan);

        Assert.True(Directory.Exists(source));
        Assert.Equal("tree", File.ReadAllText(Path.Combine(source, "file.txt")));
    }

    [Fact]
    public void Undo_MovedFolderAcrossDriveLetterRoot_RestoresTree()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string backingRoot = Path.Combine(root, "subst-backing");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(backingRoot);
        File.WriteAllText(Path.Combine(source, "file.txt"), "tree");

        string? driveLetter = FindFreeDriveLetter();
        if (driveLetter is null)
        {
            return;
        }

        RunSubst($"{driveLetter}:", backingRoot);
        try
        {
            string destination = Path.Combine($@"{driveLetter}:\", "destination");
            var service = new SafeMoveService();

            SafeMovePlan plan = service.Execute(service.Preflight(source, destination));
            Assert.False(Directory.Exists(source));
            Assert.Equal("tree", File.ReadAllText(Path.Combine(destination, "file.txt")));

            service.Undo(plan);

            Assert.True(Directory.Exists(source));
            Assert.False(Directory.Exists(destination));
            Assert.Equal("tree", File.ReadAllText(Path.Combine(source, "file.txt")));
        }
        finally
        {
            RunSubst($"{driveLetter}:", "/D");
        }
    }

    [Fact]
    public void Undo_BlocksWhenSourcePathIsReused()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "move bytes");
        var service = new SafeMoveService();
        SafeMovePlan plan = service.Execute(service.Preflight(source, destination));
        File.WriteAllText(source, "new file");

        IOException error = Assert.Throws<IOException>(() => service.Undo(plan));

        Assert.Contains("original source path is occupied", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Undo_BlocksWhenDestinationChanged()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "move bytes");
        var service = new SafeMoveService();
        SafeMovePlan plan = service.Execute(service.Preflight(source, destination));
        File.WriteAllText(destination, "changed");

        IOException error = Assert.Throws<IOException>(() => service.Undo(plan));

        Assert.Contains("destination changed", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Execute_MoveOverwrite_PreservesDestinationAndUndoRestoresBothPaths()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "source bytes");
        File.WriteAllText(destination, "destination bytes");
        var service = new SafeMoveService(new PayloadStoreManager(Path.Combine(root, "payload-root")));

        SafeMovePlan plan = service.Execute(service.PreflightOverwrite(source, destination));
        Assert.False(File.Exists(source));
        Assert.Equal("source bytes", File.ReadAllText(destination));

        service.Undo(plan);

        Assert.Equal("source bytes", File.ReadAllText(source));
        Assert.Equal("destination bytes", File.ReadAllText(destination));
    }

    [Fact]
    public void Undo_MoveOverwrite_BlocksWhenDestinationChanged()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "source bytes");
        File.WriteAllText(destination, "destination bytes");
        var service = new SafeMoveService(new PayloadStoreManager(Path.Combine(root, "payload-root")));
        SafeMovePlan plan = service.Execute(service.PreflightOverwrite(source, destination));
        File.WriteAllText(destination, "changed");

        IOException error = Assert.Throws<IOException>(() => service.Undo(plan));

        Assert.Contains("destination changed", error.Message, StringComparison.Ordinal);
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static string? FindFreeDriveLetter()
    {
        for (char letter = 'Z'; letter >= 'P'; letter--)
        {
            string root = $@"{letter}:\";
            if (!Directory.Exists(root))
            {
                return letter.ToString();
            }
        }

        return null;
    }

    private static void RunSubst(string drive, string target)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "subst.exe",
            Arguments = string.Equals(target, "/D", StringComparison.OrdinalIgnoreCase)
                ? $"{drive} /D"
                : $"{drive} \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Could not start subst.exe.");
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"subst failed with exit code {process.ExitCode}.");
        }
    }
}
