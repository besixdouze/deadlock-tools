using DeadlockTools.Core.Index;
using DeadlockTools.Core.Props;
using DeadlockTools.Core.Weapons;
using Microsoft.Data.Sqlite;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class IndexDifferTests
{
    private static IndexEntry Entry(string path, uint crc, uint size = 10) => new(path, path[(path.LastIndexOf('.') + 1)..], crc, size, 0);

    [Test]
    public void FindsAddedRemovedAndModified()
    {
        var before = new[] { Entry("models/a.vmdl_c", 1), Entry("models/b.vmdl_c", 2), Entry("clips/c.vnmclip_c", 3) }
            .ToDictionary(static e => e.Path, StringComparer.OrdinalIgnoreCase);
        var after = new[] { Entry("models/a.vmdl_c", 1), Entry("models/b.vmdl_c", 9), Entry("clips/d.vnmclip_c", 4) };

        var changes = IndexDiffer.Diff(before, after).OrderBy(static c => c.Path, StringComparer.Ordinal).ToList();

        Assert.That(changes.Select(static c => (c.Path, c.Change)), Is.EqualTo(new[]
        {
            ("clips/c.vnmclip_c", ChangeKind.Removed),
            ("clips/d.vnmclip_c", ChangeKind.Added),
            ("models/b.vmdl_c", ChangeKind.Modified),
        }));
        Assert.That(changes.Single(static c => c.Change == ChangeKind.Modified).OldCrc, Is.EqualTo(2));
        Assert.That(changes.Single(static c => c.Change == ChangeKind.Added).Kind, Is.EqualTo(ResourceKind.Clip));
    }

    [Test]
    public void SizeChangeWithSameCrcIsModified()
    {
        var before = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase) { ["x.vtex_c"] = Entry("x.vtex_c", 5, 10) };
        Assert.That(IndexDiffer.Diff(before, [Entry("x.vtex_c", 5, 11)]).Single().Change, Is.EqualTo(ChangeKind.Modified));
    }

    [Test]
    public void PathsCompareWithoutCase()
    {
        var before = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase) { ["Models/A.vmdl_c"] = Entry("Models/A.vmdl_c", 1) };
        Assert.That(IndexDiffer.Diff(before, [Entry("models/a.vmdl_c", 1)]), Is.Empty);
    }

    [Test]
    public void NoChangesWhenEqual()
    {
        var entries = new[] { Entry("a.vmat_c", 1), Entry("b.vmat_c", 2) };
        Assert.That(IndexDiffer.Diff(entries.ToDictionary(static e => e.Path), entries), Is.Empty);
    }

    [Test]
    public void ChangedArchives()
    {
        var t = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        var before = new[] { new ArchiveFile("pak01_000.vpk", 10, t), new ArchiveFile("pak01_001.vpk", 10, t), new ArchiveFile("pak01_002.vpk", 10, t) };
        var after = new[] { new ArchiveFile("pak01_000.vpk", 10, t), new ArchiveFile("pak01_001.vpk", 10, t.AddHours(1)), new ArchiveFile("pak01_003.vpk", 5, t) };

        Assert.That(IndexDiffer.ChangedArchives(before, after), Is.EqualTo(new[] { "pak01_001.vpk", "pak01_002.vpk (removed)", "pak01_003.vpk (new)" }));
    }

    [Test]
    public void SummaryNamesKindsAndCounts()
    {
        var changes = new[]
        {
            new EntryChange("a.vnmclip_c", ResourceKind.Clip, ChangeKind.Modified, 1, 2),
            new EntryChange("b.vnmclip_c", ResourceKind.Clip, ChangeKind.Modified, 1, 2),
            new EntryChange("c.vnmclip_c", ResourceKind.Clip, ChangeKind.Removed, 1, null),
            new EntryChange("m.vmdl_c", ResourceKind.Model, ChangeKind.Modified, 1, 2),
        };

        Assert.That(IndexDiffer.Summarize(changes), Is.EqualTo("1 model modified, 2 clips modified, 1 clip removed"));
    }

    [Test]
    public void AffectingMatchesDependencies()
    {
        var byPath = new Dictionary<string, EntryChange>(StringComparer.OrdinalIgnoreCase)
        {
            ["models/h/h.vmdl_c"] = new("models/h/h.vmdl_c", ResourceKind.Model, ChangeKind.Modified, 1, 2),
            ["models/other/o.vmdl_c"] = new("models/other/o.vmdl_c", ResourceKind.Model, ChangeKind.Modified, 1, 2),
        };

        Assert.That(IndexDiffer.Affecting(["MODELS/H/H.vmdl_c", "models/h/clips/idle.vnmclip_c"], byPath).Select(static c => c.Path), Is.EqualTo(new[] { "models/h/h.vmdl_c" }));
    }

    [TestCase("vmdl_c", ResourceKind.Model)]
    [TestCase("vnmclip_c", ResourceKind.Clip)]
    [TestCase("vnmgraph_c", ResourceKind.AnimGraph)]
    [TestCase("vtex_c", ResourceKind.Texture)]
    [TestCase("VMAT_C", ResourceKind.Material)]
    [TestCase("something_new_c", ResourceKind.Other)]
    public void KindsComeFromTheType(string type, ResourceKind kind) => Assert.That(ResourceKinds.FromType(type), Is.EqualTo(kind));

    [TestCase("models/a.vmdl", "models/a.vmdl_c")]
    [TestCase("models/a.vmdl_c", "models/a.vmdl_c")]
    [TestCase("resource/x.txt", "resource/x.txt")]
    public void CompiledPaths(string path, string compiled) => Assert.That(ResourceKinds.Compiled(path), Is.EqualTo(compiled));
}

public class IndexStoreTests
{
    private string path = "";

    [SetUp]
    public void CreatePath() => path = Path.Combine(Path.GetTempPath(), $"dt-index-{Guid.NewGuid():N}.db");

    [TearDown]
    public void DeleteFile()
    {
        foreach (var file in new[] { path, path + "-wal", path + "-shm" }.Where(File.Exists))
        {
            File.Delete(file);
        }
    }

    /// <summary>An index written by 0.1.1 has no column for what heroes carry. It opens, keeps its heroes and takes the column.</summary>
    [Test]
    public void AnOlderIndexLearnsWhatHeroesCarry()
    {
        var hero = new IndexedHero("hero_h", "H", "models/h/h.vmdl", true, 120, 1, "gun", "High", 0, null, DateTime.UtcNow, [], [new HeroThing("umbrella", "Umbrella", [new WeaponPart("umbrella", null)])]);
        using (var store = IndexStore.Open(path))
        {
            store.SaveHero(hero);
            Assert.That(store.LoadHeroes()["hero_h"].Things!.Single().Name, Is.EqualTo("Umbrella"));
        }

        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "alter table heroes drop column things";
            command.ExecuteNonQuery();
        }

        using (var store = IndexStore.Open(path))
        {
            Assert.That(store.LoadHeroes()["hero_h"].Things, Is.Null, "not known, so the next refresh reads the hero");
            store.SaveHero(hero with { Things = [] });
            Assert.That(store.LoadHeroes()["hero_h"].Things, Is.Empty, "read, and carries nothing");
        }
    }

    [Test]
    public void RoundTripsEntriesHeroesAndTheLastDiff()
    {
        var t = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        var first = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["models/h/h.vmdl_c"] = new("models/h/h.vmdl_c", "vmdl_c", 1, 100, 3),
            ["models/h/clips/idle.vnmclip_c"] = new("models/h/clips/idle.vnmclip_c", "vnmclip_c", 2, 50, 4),
        };

        using (var store = IndexStore.Open(path))
        {
            Assert.That(store.Build, Is.Null);
            var firstChanges = IndexDiffer.Diff(store.LoadEntries(), first.Values);
            var id = store.SaveRefresh(null, 6916, true, first, firstChanges, [new ArchiveFile("pak01_000.vpk", 5, t)], [], t);
            store.SaveHero(new IndexedHero("hero_h", "H", "models/h/h.vmdl", true, 120, 1, "gun", "High", 0, null, t, ["models/h/h.vmdl_c", "models/h/clips/idle.vnmclip_c"]));
            store.FinishRefresh(id, 1, TimeSpan.FromSeconds(2), []);
        }

        using (var store = IndexStore.Open(path))
        {
            Assert.That(store.Build, Is.EqualTo(6916));
            Assert.That(store.LoadEntries().Values, Is.EquivalentTo(first.Values));
            Assert.That(store.LoadHeroes()["hero_h"].Dependencies, Has.Count.EqualTo(2));
            Assert.That(store.LoadArchives().Single().LastWriteUtc, Is.EqualTo(t));

            var second = new Dictionary<string, IndexEntry>(first, StringComparer.OrdinalIgnoreCase)
            {
                ["models/h/clips/idle.vnmclip_c"] = new("models/h/clips/idle.vnmclip_c", "vnmclip_c", 7, 50, 4),
            };
            var changes = IndexDiffer.Diff(store.LoadEntries(), second.Values);
            var id = store.SaveRefresh(6916, 6920, false, second, changes, [new ArchiveFile("pak01_000.vpk", 6, t)], ["pak01_000.vpk"], t);
            store.FinishRefresh(id, 1, TimeSpan.FromSeconds(1), [new HeroChange("hero_h", "H", "1 clip modified")]);

            var diff = store.LastDiff()!;
            Assert.That(diff.FromBuild, Is.EqualTo(6916));
            Assert.That(diff.ToBuild, Is.EqualTo(6920));
            Assert.That(diff.FirstScan, Is.False);
            Assert.That(diff.Changes.Single().NewCrc, Is.EqualTo(7));
            Assert.That(diff.ChangedArchives, Is.EqualTo(new[] { "pak01_000.vpk" }));
            Assert.That(diff.Heroes.Single().What, Is.EqualTo("1 clip modified"));
            Assert.That(store.LoadEntries()["models/h/clips/idle.vnmclip_c"].Crc32, Is.EqualTo(7));
        }
    }

    [Test]
    public void OnlyTheLastRefreshesAreKept()
    {
        var t = DateTime.UtcNow;
        var entries = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
        using var store = IndexStore.Open(path);
        for (var i = 0; i < IndexStore.KeptRefreshes + 5; i++)
        {
            store.SaveRefresh(6916, 6916, i == 0, entries, [], [], [], t);
        }

        Assert.That(store.LastDiff()!.RefreshId, Is.EqualTo(IndexStore.KeptRefreshes + 5));
    }

    [Test]
    public void TheLastPatchOutlivesLaterQuietScans()
    {
        var t = DateTime.UtcNow;
        var first = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["models/h/h.vmdl_c"] = new("models/h/h.vmdl_c", "vmdl_c", 1, 100, 3),
        };
        var second = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["models/h/h.vmdl_c"] = new("models/h/h.vmdl_c", "vmdl_c", 2, 100, 3),
        };

        using var store = IndexStore.Open(path);
        store.SaveRefresh(null, 6916, true, first, IndexDiffer.Diff(new Dictionary<string, IndexEntry>(), first.Values), [], [], t);
        Assert.That(store.LastChangedDiff(), Is.Null, "a first scan is not a change");

        var patch = store.SaveRefresh(6916, 6920, false, second, IndexDiffer.Diff(first, second.Values), [], [], t);
        store.FinishRefresh(patch, 1, TimeSpan.Zero, [new HeroChange("hero_h", "H", "model modified")]);
        for (var i = 0; i < IndexStore.KeptRefreshes + 2; i++)
        {
            store.SaveRefresh(6920, 6920, false, second, [], [], [], t);
        }

        Assert.That(store.LastDiff()!.HasChanges, Is.False);
        var last = store.LastChangedDiff()!;
        Assert.That(last.RefreshId, Is.EqualTo(patch));
        Assert.That(last.ToBuild, Is.EqualTo(6920));
        Assert.That(last.Heroes.Single().What, Is.EqualTo("model modified"), "older than the kept refreshes, yet kept as the last patch");
        Assert.That(last.Changes.Single().Path, Is.EqualTo("models/h/h.vmdl_c"));
    }
}
