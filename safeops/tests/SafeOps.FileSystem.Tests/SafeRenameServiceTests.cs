using SafeOps.FileSystem;

namespace SafeOps.FileSystem.Tests;

public sealed class SafeRenameServiceTests
{
    [Fact]
    public void Execute_RenamesFile_AndUndoRestoresName()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "old.txt");
        File.WriteAllText(source, "rename bytes");
        var service = new SafeRenameService();

        SafeMovePlan plan = service.Execute(service.Preflight(source, "new.txt"));
        service.Undo(plan);

        Assert.True(File.Exists(source));
        Assert.False(File.Exists(Path.Combine(root, "new.txt")));
    }

    [Fact]
    public void Preflight_BlocksExistingTargetName()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "old.txt");
        File.WriteAllText(source, "old");
        File.WriteAllText(Path.Combine(root, "new.txt"), "existing");
        var service = new SafeRenameService();

        Assert.Throws<IOException>(() => service.Preflight(source, "new.txt"));
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
