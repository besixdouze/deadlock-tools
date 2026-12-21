using DeadlockTools.Core;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class PlainTextTests
{
    [Test]
    public void JoinsEachParagraphsLinesAndKeepsParagraphsApart()
    {
        const string text = "MIT License\r\n\r\nPermission is hereby granted,\r\n  free of charge.\r\n\r\n\r\nTHE SOFTWARE\nIS PROVIDED\n";

        Assert.That(PlainText.JoinWrappedLines(text),
            Is.EqualTo("MIT License\n\nPermission is hereby granted, free of charge.\n\nTHE SOFTWARE IS PROVIDED"));
    }

    [Test]
    public void TheRepositoryLicenceKeepsItsFiveParagraphs()
    {
        var licence = File.ReadAllText(Path.Combine(ArchitectureTests.RepoRoot(), "LICENSE"));

        var paragraphs = PlainText.JoinWrappedLines(licence).Split("\n\n");

        Assert.That(paragraphs, Has.Length.EqualTo(5));
        Assert.That(paragraphs[0], Is.EqualTo("MIT License"));
        Assert.That(paragraphs.All(static p => !p.Contains('\n')), Is.True);
    }
}

public class MarkdownNotesTests
{
    [Test]
    public void ReleaseNotesReadAsPlainText()
    {
        const string notes = "## What's new\r\n\r\n- **Faster** exports\r\n* Fixed `Haze`'s weapon\r\n  - see [the issue](https://example.com/1)\r\n";

        Assert.That(PlainText.FromMarkdown(notes),
            Is.EqualTo("What's new\n\n• Faster exports\n• Fixed Haze's weapon\n  • see the issue"));
    }
}
