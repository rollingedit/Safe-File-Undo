using SafeOps.FileSystem;

namespace SafeOps.FileSystem.Tests;

public sealed class FolderMergePlannerTests
{
    [Fact]
    public void Plan_ReportsCreatesOverwritesAndSkips()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        Directory.CreateDirectory(Path.Combine(source, "new-folder"));
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(source, "new-folder", "new.txt"), "new");
        File.WriteAllText(Path.Combine(source, "overwrite.txt"), "new bytes");
        File.WriteAllText(Path.Combine(destination, "overwrite.txt"), "old bytes");
        File.WriteAllText(Path.Combine(source, "same.txt"), "same");
        File.WriteAllText(Path.Combine(destination, "same.txt"), "same");

        FolderMergePlan plan = new FolderMergePlanner().Plan(source, destination);

        Assert.Equal(2, plan.Creates);
        Assert.Equal(1, plan.Overwrites);
        Assert.Equal(1, plan.Skipped);
        Assert.Equal(0, plan.Unsupported);
        Assert.True(plan.SupportsExactUndo);
    }

    [Fact]
    public void Plan_MarksFileToDirectoryCollisionUnsupported()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(Path.Combine(destination, "conflict.txt"));
        File.WriteAllText(Path.Combine(source, "conflict.txt"), "file");

        FolderMergePlan plan = new FolderMergePlanner().Plan(source, destination);

        Assert.Equal(1, plan.Unsupported);
        Assert.False(plan.SupportsExactUndo);
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
