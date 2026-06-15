using SafeOps.FileSystem;

namespace SafeOps.FileSystem.Tests;

public sealed class PayloadStoreManagerTests
{
    [Fact]
    public void SelectStore_WhenSourceParentWritable_UsesHiddenSameVolumeSidecar()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "payload source");
        string fallbackRoot = Path.Combine(root, "fallback");
        var manager = new PayloadStoreManager(fallbackRoot);

        PayloadStore store = manager.SelectStore(source);

        string sidecarRoot = Path.Combine(root, ".safe-file-undo");
        Assert.StartsWith(Path.Combine(sidecarRoot, "Payloads"), store.RootPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(store.RootPath));
        Assert.True((File.GetAttributes(sidecarRoot) & FileAttributes.Hidden) != 0);
        Assert.False(Directory.Exists(fallbackRoot));
    }

    [Fact]
    public void SelectStore_WhenDirectorySource_UsesSidecarBesideDirectory()
    {
        string root = CreateRoot();
        string sourceDirectory = Path.Combine(root, "source-directory");
        Directory.CreateDirectory(sourceDirectory);
        string fallbackRoot = Path.Combine(root, "fallback");
        var manager = new PayloadStoreManager(fallbackRoot);

        PayloadStore store = manager.SelectStore(sourceDirectory);

        Assert.StartsWith(Path.Combine(root, ".safe-file-undo", "Payloads"), store.RootPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(store.RootPath));
        Assert.False(store.RootPath.StartsWith(sourceDirectory, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SelectStore_WhenSidecarParentCannotBeResolved_UsesLocalAppDataFallback()
    {
        string root = CreateRoot();
        string fallbackRoot = Path.Combine(root, "fallback");
        var manager = new PayloadStoreManager(fallbackRoot);

        PayloadStore store = manager.SelectStore(Path.GetPathRoot(root)!);

        Assert.StartsWith(Path.Combine(fallbackRoot, "Safe File Undo", "Payloads"), store.RootPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(store.RootPath));
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.FileSystem.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
