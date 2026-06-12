namespace SafeOps.Core;

public static class SafeCopy
{
    private static readonly string[] ProhibitedUndoWords =
    [
        "probably",
        "likely",
        "maybe",
        "inferred",
        "best effort",
        "partial",
        "attempt",
        "guess"
    ];

    public static IReadOnlyList<string> FindProhibitedUndoWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        return ProhibitedUndoWords
            .Where(word => text.Contains(word, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }
}
