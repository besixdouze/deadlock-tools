namespace DeadlockTools.Core;

/// <summary>Helpers for plain-text files shown in the interface.</summary>
public static class PlainText
{
    /// <summary>
    /// Joins the lines of each paragraph of a text wrapped at a fixed width (a licence file), so it can wrap to the
    /// space it is shown in. Paragraphs stay apart, separated by one blank line.
    /// </summary>
    public static string JoinWrappedLines(string text)
    {
        var paragraphs = text.ReplaceLineEndings("\n").Trim()
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(static p => string.Join(' ', p.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)))
            .Where(static p => p.Length > 0);
        return string.Join("\n\n", paragraphs);
    }
}
