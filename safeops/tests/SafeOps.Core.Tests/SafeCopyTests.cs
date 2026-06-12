using SafeOps.Core;

namespace SafeOps.Core.Tests;

public sealed class SafeCopyTests
{
    [Fact]
    public void FindProhibitedUndoWords_FindsVagueUndoLanguage()
    {
        IReadOnlyList<string> words = SafeCopy.FindProhibitedUndoWords("This probably restores a partial undo.");

        Assert.Contains("probably", words);
        Assert.Contains("partial", words);
    }
}
