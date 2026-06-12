using SafeOps.FileSystem;

namespace SafeOps.FileSystem.Tests;

public sealed class SafeDeleteServiceTests
{
    [Fact]
    public void Execute_MovesFileToPayload_AndUndoRestoresBytes()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        string payloadRoot = Path.Combine(root, "payload-root");
        File.WriteAllText(source, "exact bytes");
        SafeDeleteService service = CreateService(payloadRoot);

        SafeDeletePlan plan = service.Preflight(source);
        service.Execute(plan);

        Assert.False(File.Exists(source));
        Assert.True(File.Exists(plan.PayloadPath));

        service.Undo(plan);

        Assert.True(File.Exists(source));
        Assert.Equal("exact bytes", File.ReadAllText(source));
        Assert.False(File.Exists(plan.PayloadPath));
    }

    [Fact]
    public void Execute_MovesFolderToPayload_AndUndoRestoresTree()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "folder");
        Directory.CreateDirectory(Path.Combine(source, "nested"));
        File.WriteAllText(Path.Combine(source, "nested", "file.txt"), "folder bytes");
        SafeDeleteService service = CreateService(Path.Combine(root, "payload-root"));

        SafeDeletePlan plan = service.Preflight(source);
        service.Execute(plan);
        service.Undo(plan);

        Assert.True(Directory.Exists(source));
        Assert.Equal("folder bytes", File.ReadAllText(Path.Combine(source, "nested", "file.txt")));
    }

    [Fact]
    public void Undo_BlocksWhenOriginalPathIsOccupied()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "original");
        SafeDeleteService service = CreateService(Path.Combine(root, "payload-root"));

        SafeDeletePlan plan = service.Preflight(source);
        service.Execute(plan);
        File.WriteAllText(source, "new file");

        IOException error = Assert.Throws<IOException>(() => service.Undo(plan));
        Assert.Contains("Undo blocked", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Preflight_RejectsMissingPath()
    {
        SafeDeleteService service = CreateService(Path.Combine(CreateRoot(), "payload-root"));

        Assert.Throws<NotSupportedException>(() => service.Preflight(Path.Combine(CreateRoot(), "missing.txt")));
    }

    [Fact]
    public void Execute_UnicodeFileName_AndUndoRestoresFile()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "safeops-unicode-नमस्ते-例.txt");
        File.WriteAllText(source, "unicode bytes");
        SafeDeleteService service = CreateService(Path.Combine(root, "payload-root"));

        SafeDeletePlan plan = service.Preflight(source);
        service.Execute(plan);
        service.Undo(plan);

        Assert.True(File.Exists(source));
        Assert.Equal("unicode bytes", File.ReadAllText(source));
    }

    [Fact]
    public void Execute_HiddenFile_AndUndoRestoresHiddenAttribute()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "hidden.txt");
        File.WriteAllText(source, "hidden bytes");
        File.SetAttributes(source, File.GetAttributes(source) | FileAttributes.Hidden);
        SafeDeleteService service = CreateService(Path.Combine(root, "payload-root"));

        SafeDeletePlan plan = service.Preflight(source);
        service.Execute(plan);
        service.Undo(plan);

        Assert.True(File.Exists(source));
        Assert.True(File.GetAttributes(source).HasFlag(FileAttributes.Hidden));
    }

    [Fact]
    public void Execute_ReadOnlyFile_AndUndoRestoresReadOnlyAttribute()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "readonly.txt");
        File.WriteAllText(source, "readonly bytes");
        File.SetAttributes(source, File.GetAttributes(source) | FileAttributes.ReadOnly);
        SafeDeleteService service = CreateService(Path.Combine(root, "payload-root"));

        SafeDeletePlan plan = service.Preflight(source);
        service.Execute(plan);
        service.Undo(plan);

        Assert.True(File.Exists(source));
        Assert.True(File.GetAttributes(source).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public void Execute_LongNestedPath_AndUndoRestoresFile()
    {
        string root = CreateRoot();
        string nested = root;
        for (int index = 0; index < 6; index++)
        {
            nested = Path.Combine(nested, $"long-segment-{index:00}-safeops");
        }

        Directory.CreateDirectory(nested);
        string source = Path.Combine(nested, "safeops-long-path-file.txt");
        File.WriteAllText(source, "long path bytes");
        Assert.True(source.Length > 180);
        SafeDeleteService service = CreateService(Path.Combine(root, "payload-root"));

        SafeDeletePlan plan = service.Preflight(source);
        service.Execute(plan);
        service.Undo(plan);

        Assert.True(File.Exists(source));
        Assert.Equal("long path bytes", File.ReadAllText(source));
    }

    private static SafeDeleteService CreateService(string payloadRoot)
    {
        return new SafeDeleteService(new PayloadStoreManager(payloadRoot));
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
