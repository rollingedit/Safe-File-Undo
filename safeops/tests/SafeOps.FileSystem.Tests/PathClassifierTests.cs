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
}
