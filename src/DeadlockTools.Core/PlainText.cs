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

    /// <summary>
    /// Release notes written in Markdown, as readable plain text: headings without their #, list items with a bullet,
    /// emphasis and code marks removed, links as their text. Not a renderer; enough for short notes.
    /// </summary>
    public static string FromMarkdown(string markdown)
    {
        var lines = markdown.ReplaceLineEndings("\n").Trim().Split('\n').Select(static line =>
        {
            var text = line.TrimEnd();
            var trimmed = text.TrimStart();
            var indent = text[..(text.Length - trimmed.Length)];
            if (trimmed.StartsWith('#'))
            {
                trimmed = trimmed.TrimStart('#').TrimStart();
            }
            else if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                trimmed = "• " + trimmed[2..];
            }

            trimmed = System.Text.RegularExpressions.Regex.Replace(trimmed, @"\[([^\]]+)\]\([^)]+\)", "$1");
            return indent + trimmed.Replace("**", "").Replace("__", "").Replace("`", "");
        });
        return string.Join('\n', lines);
    }
}
