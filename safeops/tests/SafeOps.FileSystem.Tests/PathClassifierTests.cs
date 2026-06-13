using SafeOps.FileSystem;

namespace SafeOps.FileSystem.Tests;

public sealed class PathClassifierTests
{
    [Fact]
    public void ClassifyForExactUndo_RejectsRelativePaths()
    {
        PathSupportResult result = PathClassifier.ClassifyForExactUndo(@"relative\file.txt");

        Assert.False(result.SupportsExactUndo);
        Assert.Equal(PathSupportStatus.UnsupportedVirtualOrRelativePath, result.Status);
    }

    [Fact]
    public void ClassifyForExactUndo_RejectsNetworkShares()
    {
        PathSupportResult result = PathClassifier.ClassifyForExactUndo(@"\\server\share\file.txt");

        Assert.False(result.SupportsExactUndo);
        Assert.Equal(PathSupportStatus.UnsupportedNetworkShare, result.Status);
    }

    [Fact]
    public void ClassifyForExactUndo_RejectsExtendedUncNetworkShares()
    {
        PathSupportResult result = PathClassifier.ClassifyForExactUndo(@"\\?\UNC\server\share\file.txt");

        Assert.False(result.SupportsExactUndo);
        Assert.Equal(PathSupportStatus.UnsupportedNetworkShare, result.Status);
    }

    [Fact]
    public void ClassifyForExactUndo_RejectsShellVirtualPaths()
    {
        PathSupportResult result = PathClassifier.ClassifyForExactUndo("shell:Downloads");

        Assert.False(result.SupportsExactUndo);
        Assert.Equal(PathSupportStatus.UnsupportedVirtualOrRelativePath, result.Status);
    }

    [Fact]
    public void ClassifyForExactUndo_RejectsZipVirtualPaths()
    {
        string path = Path.Combine(Path.GetTempPath(), "archive.zip", "inside.txt");

        PathSupportResult result = PathClassifier.ClassifyForExactUndo(path);

        Assert.False(result.SupportsExactUndo);
        Assert.Equal(PathSupportStatus.UnsupportedZipVirtualFolder, result.Status);
    }

    [Fact]
    public void ClassifyForExactUndo_RejectsOfflineCloudPlaceholders()
    {
        string path = Path.Combine(Path.GetTempPath(), $"safeops-offline-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "cloud");

        try
        {
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Offline);

            PathSupportResult result = PathClassifier.ClassifyForExactUndo(path);

            Assert.False(result.SupportsExactUndo);
            Assert.Equal(PathSupportStatus.UnsupportedCloudPlaceholder, result.Status);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }

    [Fact]
    public void ClassifyForExactUndo_AcceptsExistingLocalFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"safeops-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "safeops");

        try
        {
            PathSupportResult result = PathClassifier.ClassifyForExactUndo(path);

            Assert.True(result.SupportsExactUndo);
            Assert.Equal(PathSupportStatus.SupportedExact, result.Status);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ClassifyForExactUndo_RejectsJunctionReparsePoint()
    {
        string root = Path.Combine(Path.GetTempPath(), $"safeops-junction-{Guid.NewGuid():N}");
        string target = Path.Combine(root, "target");
        string junction = Path.Combine(root, "junction");
        Directory.CreateDirectory(target);

        try
        {
            CreateJunction(junction, target);

            PathSupportResult result = PathClassifier.ClassifyForExactUndo(junction);

            Assert.False(result.SupportsExactUndo);
            Assert.Equal(PathSupportStatus.UnsupportedReparsePoint, result.Status);
            Assert.Contains("Reparse points", result.Reason, StringComparison.Ordinal);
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
