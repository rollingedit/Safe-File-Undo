using SafeOps.FileSystem;

namespace SafeOps.FileSystem.Tests;

public sealed class SafeReplaceServiceTests
{
    [Fact]
    public void Execute_ReplaceFile_AndUndoRestoresOriginalBytes()
    {
        string root = CreateRoot();
        string replacement = Path.Combine(root, "replacement.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(replacement, "replacement bytes");
        File.WriteAllText(destination, "original bytes");
        var service = new SafeReplaceService(new PayloadStoreManager(Path.Combine(root, "payload-root")));

        SafeCopyPlan plan = service.Execute(service.Preflight(replacement, destination));
        service.Undo(plan);

        Assert.Equal("original bytes", File.ReadAllText(destination));
        Assert.True(File.Exists(replacement));
    }

    [Fact]
    public void Preflight_RejectsMissingDestination()
    {
        string root = CreateRoot();
        string replacement = Path.Combine(root, "replacement.txt");
        File.WriteAllText(replacement, "replacement bytes");
        var service = new SafeReplaceService(new PayloadStoreManager(Path.Combine(root, "payload-root")));

        Assert.Throws<FileNotFoundException>(() => service.Preflight(replacement, Path.Combine(root, "missing.txt")));
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
