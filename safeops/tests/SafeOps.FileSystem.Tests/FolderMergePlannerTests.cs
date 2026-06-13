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

    [Fact]
    public void Plan_MarksJunctionUnsupportedAndDoesNotTraverseIt()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string destination = Path.Combine(root, "destination");
        string target = Path.Combine(root, "target");
        string junction = Path.Combine(source, "junction");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "target-file.txt"), "target");

        try
        {
            CreateJunction(junction, target);

            FolderMergePlan plan = new FolderMergePlanner().Plan(source, destination);

            FolderMergeItem item = Assert.Single(plan.Items);
            Assert.Equal(FolderMergeAction.Unsupported, item.Action);
            Assert.Equal(junction, item.SourcePath);
            Assert.Contains("Reparse points", item.Reason, StringComparison.Ordinal);
            Assert.Equal(1, plan.Unsupported);
            Assert.False(plan.SupportsExactUndo);
        }
        finally
        {
            RemoveJunction(junction);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void Plan_RejectsJunctionSourceRoot()
    {
        string root = CreateRoot();
        string target = Path.Combine(root, "target");
        string source = Path.Combine(root, "source-junction");
        string destination = Path.Combine(root, "destination");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(destination);

        try
        {
            CreateJunction(source, target);

            NotSupportedException error = Assert.Throws<NotSupportedException>(
                () => new FolderMergePlanner().Plan(source, destination));
            Assert.Contains("Reparse points", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            RemoveJunction(source);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void Plan_RejectsJunctionDestinationRoot()
    {
        string root = CreateRoot();
        string source = Path.Combine(root, "source");
        string target = Path.Combine(root, "target");
        string destination = Path.Combine(root, "destination-junction");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(target);

        try
        {
            CreateJunction(destination, target);

            NotSupportedException error = Assert.Throws<NotSupportedException>(
                () => new FolderMergePlanner().Plan(source, destination));
            Assert.Contains("Reparse points", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            RemoveJunction(destination);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "SafeOps.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void CreateJunction(string junction, string target)
    {
        using var process = new System.Diagnostics.Process();
        process.StartInfo = new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        process.StartInfo.ArgumentList.Add("/c");
        process.StartInfo.ArgumentList.Add("mklink");
        process.StartInfo.ArgumentList.Add("/J");
        process.StartInfo.ArgumentList.Add(junction);
        process.StartInfo.ArgumentList.Add(target);
        process.Start();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Failed to create junction. stdout: {process.StandardOutput.ReadToEnd()} stderr: {process.StandardError.ReadToEnd()}");
        }
    }

    private static void RemoveJunction(string junction)
    {
        if (!Directory.Exists(junction))
        {
            return;
        }

        using var process = new System.Diagnostics.Process();
        process.StartInfo = new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        process.StartInfo.ArgumentList.Add("/c");
        process.StartInfo.ArgumentList.Add("rmdir");
        process.StartInfo.ArgumentList.Add(junction);
        process.Start();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Failed to remove junction. stdout: {process.StandardOutput.ReadToEnd()} stderr: {process.StandardError.ReadToEnd()}");
        }
    }
}
