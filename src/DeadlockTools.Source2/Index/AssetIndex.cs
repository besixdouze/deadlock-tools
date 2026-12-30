using System.Diagnostics;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Index;
using DeadlockTools.Core.Props;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Vpk;

namespace DeadlockTools.Source2.Index;

/// <summary>
/// Keeps <see cref="IndexStore"/> in step with the game. Every refresh compares the whole VPK directory (path, CRC32,
/// size; no file data is read) and the archives on disk. A hero is read again only when it is new, its record changed,
/// or a file it depends on (model, graphs, clips, materials, textures) changed. Nothing is written to the game folder.
/// </summary>
public sealed class AssetIndex(GameSession session, IndexStore store, OverridesFile? overrides = null) : IAssetIndex
{
    public Task<IndexDiff> RefreshAsync(GameInstall game, IProgress<JobProgress> progress, CancellationToken ct)
    {
        if (!string.Equals(Path.GetFullPath(game.PakDirPath), Path.GetFullPath(session.Install.PakDirPath), StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The index session is open on another install.", nameof(game));
        }

        return Task.Run(() => Refresh(progress, ct), ct);
    }

    /// <param name="rereadAllHeroes">Read every hero again even when nothing it depends on changed.</param>
    public IndexDiff Refresh(IProgress<JobProgress> progress, CancellationToken ct, bool rereadAllHeroes = false)
    {
        var stopwatch = Stopwatch.StartNew();
        var scanned = DateTime.UtcNow;

        progress.Report(new JobProgress("Reading the archive directory"));
        var entries = session.ListEntries();
        var current = new Dictionary<string, IndexEntry>(entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            current.TryAdd(entry.Path, entry);
        }

        progress.Report(new JobProgress("Comparing with the last scan"));
        var before = store.LoadEntries();
        var firstScan = before.Count == 0;
        var changes = IndexDiffer.Diff(before, current.Values);
        var archives = session.ListArchives();
        var changedArchives = firstScan ? [] : IndexDiffer.ChangedArchives(store.LoadArchives(), archives);
        ct.ThrowIfCancellationRequested();

        var fromBuild = store.Build;
        var refreshId = store.SaveRefresh(fromBuild, session.Install.Build, firstScan, current, changes, archives, changedArchives, scanned);

        var (heroChanges, reread) = RefreshHeroes(changes, firstScan, rereadAllHeroes, progress, ct);
        store.FinishRefresh(refreshId, reread, stopwatch.Elapsed, heroChanges);

        return new IndexDiff(refreshId, fromBuild, session.Install.Build, scanned, firstScan, current.Count,
            firstScan ? [] : changes, changedArchives, heroChanges, reread, stopwatch.Elapsed);
    }

    private (List<HeroChange> Changes, int Reread) RefreshHeroes(List<EntryChange> changes, bool firstScan, bool rereadAll, IProgress<JobProgress> progress, CancellationToken ct)
    {
        progress.Report(new JobProgress("Reading hero records"));
        var catalog = new HeroCatalog(session, overrides);
        var records = catalog.List().Where(static h => h.ModelPath is not null).ToList();
        var indexed = store.LoadHeroes();
        var changesByPath = changes.GroupBy(static c => c.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.OrdinalIgnoreCase);
        var heroChanges = new List<HeroChange>();

        foreach (var gone in indexed.Values.Where(h => records.All(r => r.Id != h.Id)))
        {
            store.RemoveHero(gone.Id);
            heroChanges.Add(new HeroChange(gone.Id, gone.Name, "hero record removed"));
        }

        var work = new List<(HeroSummary Record, string? Why)>();
        foreach (var record in records)
        {
            var old = indexed.GetValueOrDefault(record.Id);
            string? why = old switch
            {
                null => firstScan ? "" : "new hero record",
                _ when !string.Equals(old.Model, record.ModelPath, StringComparison.OrdinalIgnoreCase) => $"model moved from {old.Model} to {record.ModelPath}",
                _ when old.Released != record.IsReleased => record.IsReleased ? "now released" : "no longer released",
                _ => IndexDiffer.Affecting(old.Dependencies, changesByPath) is { Count: > 0 } touched ? IndexDiffer.Summarize(touched) : null,
            };

            if (why is null && old is not null && old.Name != record.Name)
            {
                why = $"renamed from {old.Name}";
            }

            // A hero an older version of the app read lacks what the hero carries. That is no change of the game's.
            if (why is not null || rereadAll || old?.Things is null)
            {
                work.Add((record, why));
            }
        }

        for (var i = 0; i < work.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (record, why) = work[i];
            progress.Report(new JobProgress($"Reading {record.Name}", i + 1, work.Count));

            var old = indexed.GetValueOrDefault(record.Id);
            var hero = ReadHero(catalog, record);
            store.SaveHero(hero);

            if (!string.IsNullOrEmpty(why))
            {
                var counts = old is not null && old.Clips != hero.Clips ? $"; clips {old.Clips} -> {hero.Clips}" : "";
                var failed = hero.Error is not null ? $"; now fails: {hero.Error}" : "";
                heroChanges.Add(new HeroChange(record.Id, record.Name, why + counts + failed));
            }
        }

        return (heroChanges, work.Count);
    }

    /// <summary>One broken hero never stops the scan: the failure is stored with its kind as the hero's error.</summary>
    private IndexedHero ReadHero(HeroCatalog catalog, HeroSummary record)
    {
        try
        {
            var detail = catalog.Load(record.Id);
            return new IndexedHero(record.Id, record.Name, record.ModelPath, record.IsReleased, detail.BoneCount,
                detail.Clips.Count(static c => c.Loaded),
                detail.Weapon.Parts.Count > 0 ? string.Join(", ", detail.Weapon.Parts) : "",
                detail.Weapon.Confidence.ToString(), detail.Warnings.Count, null, DateTime.UtcNow, DependenciesOf(detail), HeroThings.Of(detail));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            var kind = e is AssetFailureException failure ? failure.Kind : Resources.Classify(e, record.ModelPath!, "").Kind;
            return new IndexedHero(record.Id, record.Name, record.ModelPath, record.IsReleased, 0, 0, "", "NotFound", 0,
                $"{FailureKinds.Describe(kind)}: {e.Message}", DateTime.UtcNow, [ResourceKinds.Compiled(record.ModelPath!)], []);
        }
    }

    /// <summary>The files a hero is built from, as compiled VPK paths.</summary>
    internal static List<string> DependenciesOf(HeroDetail detail) =>
        [.. new[] { detail.Hero.ModelPath! }
            .Concat(detail.AnimationGraphs)
            .Concat(detail.Clips.Select(static c => c.Path))
            .Concat(detail.Materials.Select(static m => m.Path))
            .Concat(detail.Materials.SelectMany(static m => m.Textures.Values))
            .Where(static p => !string.IsNullOrEmpty(p))
            .Select(ResourceKinds.Compiled)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
}
