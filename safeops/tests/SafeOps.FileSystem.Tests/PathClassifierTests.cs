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
