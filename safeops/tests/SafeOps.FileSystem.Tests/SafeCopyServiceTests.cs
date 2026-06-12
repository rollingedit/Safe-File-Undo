using SafeOps.FileSystem;

namespace SafeOps.FileSystem.Tests;

public sealed class SafeCopyServiceTests
{
    [Fact]
    public void Execute_CopyFileToEmptyDestination_AndUndoDeletesCreatedCopyOnly()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "copy.txt");
        File.WriteAllText(source, "copy bytes");
        SafeCopyService service = CreateService(root);

        SafeCopyPlan plan = service.Execute(service.Preflight(source, destination));
        service.Undo(plan);

        Assert.True(File.Exists(source));
        Assert.False(File.Exists(destination));
        Assert.Equal("copy bytes", File.ReadAllText(source));
    }

    [Fact]
    public void Execute_CopyOverwrite_PreservesAndRestoresOriginalDestination()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "new bytes");
        File.WriteAllText(destination, "old bytes");
        SafeCopyService service = CreateService(root);

        SafeCopyPlan plan = service.Execute(service.Preflight(source, destination));
        Assert.Equal("new bytes", File.ReadAllText(destination));

        service.Undo(plan);

        Assert.Equal("old bytes", File.ReadAllText(destination));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public void Undo_CopyOverwrite_BlocksWhenDestinationChanged()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string destination = Path.Combine(root, "destination.txt");
        File.WriteAllText(source, "new bytes");
        File.WriteAllText(destination, "old bytes");
        SafeCopyService service = CreateService(root);
        SafeCopyPlan plan = service.Execute(service.Preflight(source, destination));
        File.WriteAllText(destination, "changed");

        IOException error = Assert.Throws<IOException>(() => service.Undo(plan));

        Assert.Contains("destination changed", error.Message, StringComparison.Ordinal);
    }

    private static SafeCopyService CreateService(string root)
    {
        return new SafeCopyService(new PayloadStoreManager(Path.Combine(root, "payload-root")));
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
