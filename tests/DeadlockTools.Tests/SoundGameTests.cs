using DeadlockTools.Core.Audio;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Audio;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Vpk;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>Voice lines and sounds as the installed game has them. Set DEADLOCK_TOOLS_GAME_DIR to run these.</summary>
[Category("RequiresGame")]
public class SoundGameTests
{
    private GameSession? session;
    private SoundCatalog? catalog;
    private string temp = "";

    [OneTimeSetUp]
    public void Open()
    {
        var folder = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_GAME_DIR");
        if (string.IsNullOrEmpty(folder))
        {
            Assert.Ignore("Set DEADLOCK_TOOLS_GAME_DIR to the Deadlock folder to run game tests.");
        }

        session = GameSession.Open(new SteamGameLocator().Validate(folder).Value!);
        catalog = new SoundCatalog(session);
        temp = Directory.CreateTempSubdirectory("dt-sounds-").FullName;
    }

    [OneTimeTearDown]
    public void Close()
    {
        session?.Dispose();
        if (temp.Length > 0)
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Test]
    public void EveryReleasedHeroSpeaks()
    {
        var speakers = catalog!.Speakers();
        var released = new HeroCatalog(session!).List().Where(static h => h.IsReleased).ToList();
        SoundGroup[] everybody = [SoundGroup.Abilities, SoundGroup.Menus, SoundGroup.Pings, SoundGroup.Efforts, SoundGroup.Effects];
        var without = new Dictionary<SoundGroup, int>();
        Assert.That(released.Select(static h => h.Name).Except(speakers.Select(static s => s.Name)), Is.Empty);
        Assert.Multiple(() =>
        {
            foreach (var speaker in speakers.Where(static s => s.Hero?.IsReleased == true))
            {
                var groups = catalog.Lines(speaker).CountBy(static l => l.Group).ToDictionary();
                TestContext.Out.WriteLine($"{speaker.Name,-16} {speaker.Count,5}: {string.Join(", ", groups.Select(static g => $"{g.Key} {g.Value}"))}");
                Assert.That(everybody.Except(groups.Keys), Is.Empty, speaker.Name);
                foreach (var group in Enum.GetValues<SoundGroup>().Where(g => g != SoundGroup.Lines && !groups.ContainsKey(g)))
                {
                    without[group] = without.GetValueOrDefault(group) + 1;
                }
            }
        });
        // Some heroes have not been given every kind yet (build 6965: Drifter has no lines for items, Sinclair none for kills).
        Assert.That(without.Values, Has.All.LessThan(released.Count / 5));
    }

    [Test]
    public void NearlyEverythingSaidHasItsText()
    {
        Assert.That(catalog!.HasText);
        var said = catalog.Speakers().SelectMany(catalog.Lines).Where(static l => l.Group is not (SoundGroup.Efforts or SoundGroup.Effects)).ToList();
        var with = said.Count(static l => l.Text is not null);
        TestContext.Out.WriteLine($"{with:N0} of {said.Count:N0} lines have text");
        Assert.That((double)with / said.Count, Is.GreaterThan(0.95));
    }

    [Test]
    public void TheOthersAreNamedAndFileNamesAreUnique()
    {
        foreach (var speaker in catalog!.Speakers())
        {
            var lines = catalog.Lines(speaker);
            Assert.That(lines.Select(static l => (l.Group, l.FileName.ToLowerInvariant())), Is.Unique, speaker.Name);
            Assert.That(lines, Has.Count.EqualTo(speaker.Count));
            if (speaker.Hero is null)
            {
                TestContext.Out.WriteLine($"{speaker.Id}: {speaker.Name}, {speaker.Count}");
                Assert.That(lines.Select(static l => l.Group).Distinct(), Is.EqualTo(new[] { SoundGroup.Lines }));
            }
        }

        Assert.That(catalog.Speakers().Select(static s => s.Name), Is.Unique);
    }

    [Test]
    public void ConversationsHaveBothSides()
    {
        var speaker = catalog!.Speakers().First(static s => s.Hero?.IsReleased == true);
        var conversations = catalog.Conversations(speaker);
        Assert.That(conversations, Is.Not.Empty);
        Assert.That(conversations.Count(static c => c.Lines.Select(static l => l.Speaker).Distinct().Count() > 1), Is.GreaterThan(conversations.Count * 0.9));
        Assert.That(conversations.Select(static c => c.Title), Is.Unique);
    }

    /// <summary>Every sound of one hero, read whole and decoded: the length the game states is the length that comes out.</summary>
    [Test]
    public void EverySoundOfAHeroDecodes()
    {
        var speaker = catalog!.Speakers().First(static s => s.Hero?.IsReleased == true);
        // Reading needs the archive to itself; decoding does not.
        var stored = catalog.Lines(speaker).Where(l => SoundReader.ReadSeconds(session!, l.Path) > 0).Select(l => (l.Path, Sound: SoundReader.Read(session!, l.Path))).ToList();
        Assert.That(stored, Has.Count.GreaterThan(speaker.Count * 0.99));
        Parallel.ForEach(stored, static s => Assert.That(SoundReader.Decode(s.Sound, s.Path).Seconds, Is.EqualTo(s.Sound.Seconds).Within(0.06), s.Path));
    }

    [Test]
    public void AnExportHasTheFilesAndTheListOfWhatIsSaid()
    {
        var speaker = catalog!.Speakers().First(static s => s.Hero?.IsReleased == true);
        var lines = catalog.Lines(speaker).Where(static l => l is { Group: SoundGroup.Kills, Text: not null }).Take(5).ToList();
        var exporter = new SoundExporter(session!);

        var mp3 = exporter.Export(speaker, lines, catalog.LinesWithReplies(speaker), temp, SoundFormat.Original);
        Assert.That((mp3.Written, mp3.Problems.Count), Is.EqualTo((5, 0)));
        Assert.That(mp3.Folder, Is.EqualTo(Path.Combine(temp, "Audio", speaker.Name)));
        var file = Path.Combine(mp3.Folder, "Kills", lines[0].FileName + ".mp3");
        Assert.That(File.ReadAllBytes(file), Is.EqualTo(SoundReader.Read(session!, lines[0].Path).Bytes), "the game's own bytes");

        var wav = exporter.Export(speaker, lines[..1], catalog.LinesWithReplies(speaker), temp, SoundFormat.Wav);
        Assert.That(wav.Written, Is.EqualTo(1));
        var bytes = File.ReadAllBytes(Path.ChangeExtension(file, ".wav"));
        Assert.That(System.Text.Encoding.ASCII.GetString(bytes, 0, 4), Is.EqualTo("RIFF"));

        var list = File.ReadAllLines(Path.Combine(mp3.Folder, $"{speaker.Name} lines.csv"));
        Assert.That(list, Has.Length.EqualTo(1 + 5 + 1), "both exports are in it");
        Assert.That(list[0], Is.EqualTo("File,Group,About,Text"));
    }
}
