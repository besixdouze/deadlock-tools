using DeadlockTools.Core;
using DeadlockTools.Core.Audio;
using DeadlockTools.Core.Export;
using DeadlockTools.Source2.Audio;
using DeadlockTools.Source2.Vpk;

namespace DeadlockTools.Cli;

/// <summary>The audio command, and export --audio: voice lines and the other sounds of a hero.</summary>
internal static class AudioCommand
{
    public static int List(SoundCatalog catalog, CliArgs options)
    {
        if (options.Positional.Count == 0)
        {
            foreach (var one in catalog.Speakers())
            {
                Console.WriteLine($"  {one.Name + (one.Hero is { IsReleased: false } ? " (not released)" : ""),-34} {one.Id,-26} {one.Count,6:N0} sounds");
            }

            return Missing(catalog);
        }

        var speaker = catalog.Find(options.Positional[0]);
        var lines = Choose(catalog.Lines(speaker), options);
        foreach (var group in lines.GroupBy(static l => l.Group))
        {
            Console.WriteLine($"{SoundRules.Title(group.Key)} ({group.Count():N0})");
            foreach (var line in group)
            {
                Console.WriteLine($"  {line.FileName,-52} {line.Text ?? $"[{line.Title}]"}");
            }
        }

        Console.WriteLine($"{Plural.Of(lines.Count, "sound")} of {speaker.Name}");
        return Missing(catalog);
    }

    public static int Export(GameSession session, SoundCatalog catalog, CliArgs options, IProgress<JobProgress>? progress)
    {
        var name = options.Positional.FirstOrDefault() ?? throw new UsageException("export --audio needs a hero, e.g. export haze --audio --out exports");
        var output = options.Value("--out") ?? throw new UsageException("export needs --out <folder>");
        var speaker = catalog.Find(name);
        var lines = Choose(catalog.Lines(speaker), options);
        if (lines.Count == 0)
        {
            Console.Error.WriteLine($"No sound of {speaker.Name} matches.");
            return ExitCodes.Failed;
        }

        var result = new SoundExporter(session).Export(speaker, lines, catalog.LinesWithReplies(speaker), Path.GetFullPath(output), options.Has("--wav") ? SoundFormat.Wav : SoundFormat.Original, progress);
        foreach (var problem in result.Problems)
        {
            Console.Error.WriteLine($"  {problem}");
        }

        Console.WriteLine($"{Plural.Of(result.Written, "sound")} of {speaker.Name}, {result.Bytes / 1e6:N1} MB, in {result.Folder}");
        return result.Written == 0 ? ExitCodes.Failed : result.Problems.Count > 0 ? ExitCodes.Warnings : ExitCodes.Ok;
    }

    private static List<SoundLine> Choose(IReadOnlyList<SoundLine> lines, CliArgs options)
    {
        var groups = options.Value("--group")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static g => SoundRules.ParseGroup(g) ?? throw new UsageException($"No group of sounds is called \"{g}\"."))
            .ToHashSet();
        var words = options.Positional.Skip(1).ToList();
        return [.. lines.Where(l => groups?.Contains(l.Group) != false && words.All(w => SoundRules.Matches(l, w)))];
    }

    private static int Missing(SoundCatalog catalog)
    {
        if (catalog.HasText)
        {
            return ExitCodes.Ok;
        }

        Console.Error.WriteLine($"The game's subtitles ({SoundCatalog.TextFile}) were not found, so the lines have no text.");
        return ExitCodes.Warnings;
    }
}
