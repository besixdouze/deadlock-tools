using System.Diagnostics;
using DeadlockTools.Core;
using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Doctor;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Index;
using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Vpk;

namespace DeadlockTools.Source2.Doctor;

/// <summary>
/// The doctor pass over every released hero: load the model, count bones and clips, find the weapon, check that
/// every texture the materials name exists, test-export one clip and check the package structurally.
/// One hero failing never stops the others; each failure keeps its <see cref="FailureKind"/>.
/// </summary>
public sealed class DoctorRunner(GameSession session, OverridesFile? overrides)
{
    /// <param name="exportFolder">Test packages are written here, one folder per hero.</param>
    /// <param name="only">Hero IDs or names to check; empty means every released hero.</param>
    public DoctorRun Run(string exportFolder, IReadOnlyList<string> only, IndexDiff? index, IProgress<JobProgress> progress, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        var catalog = new HeroCatalog(session, overrides);
        var exporter = new GltfPackageExporter(session, catalog, overrides);

        var heroes = catalog.List().Where(static h => h.IsReleased).OrderBy(static h => h.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (only.Count > 0)
        {
            var wanted = only.Select(catalog.Find).Select(static h => h.Id).ToHashSet(StringComparer.Ordinal);
            heroes = [.. heroes.Where(h => wanted.Contains(h.Id))];
        }

        var crcByPath = session.ListEntries().ToDictionary(static e => e.Path, static e => e.Crc32, StringComparer.OrdinalIgnoreCase);
        var results = new List<DoctorHero>();
        for (var i = 0; i < heroes.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report(new JobProgress($"{heroes[i].Name}", i + 1, heroes.Count));
            results.Add(Check(heroes[i], catalog, exporter, exportFolder, crcByPath, ct));
        }

        return new DoctorRun(session.Install.Build, overrides?.LastTestedBuild, Branding.AppVersion, ParserInfo.Description,
            started, stopwatch.Elapsed, results, index);
    }

    private DoctorHero Check(HeroSummary hero, HeroCatalog catalog, GltfPackageExporter exporter, string exportFolder,
        Dictionary<string, uint> crcByPath, CancellationToken ct)
    {
        uint? modelCrc = hero.ModelPath is { } model && crcByPath.TryGetValue(ResourceKinds.Compiled(model), out var crc) ? crc : null;
        var errors = new List<DoctorProblem>();

        HeroDetail detail;
        try
        {
            detail = catalog.Load(hero.Id, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            var failure = e as AssetFailureException ?? Resources.Classify(e, hero.ModelPath ?? hero.Id, "Could not read the hero");
            errors.Add(new DoctorProblem(failure.Kind, failure.Message));
            return new DoctorHero(hero.Id, hero.Name, hero.ModelPath, modelCrc, 0, 0, 0, [], "", WeaponConfidence.NotFound, "", 0, [], [], null, null, null, null, null, errors);
        }

        var loadedClips = detail.Clips.Where(static c => c.Loaded).ToList();
        var missingClips = detail.Clips.Where(static c => !c.Loaded).Select(static c => c.Path).Order(StringComparer.Ordinal).ToList();

        // Every texture a material names must be in the game files; a missing one would export as a blank slot.
        var missingTextures = new List<string>();
        foreach (var material in detail.Materials)
        {
            if (!material.Loaded)
            {
                missingTextures.Add($"{material.Path} (the material itself)");
                continue;
            }

            missingTextures.AddRange(material.Textures.Values
                .Where(static t => t.Length > 0)
                .Where(t => !session.ExistsCompiled(t))
                .Select(t => $"{t} (in {material.Path[(material.Path.LastIndexOf('/') + 1)..]})"));
        }

        var shaders = detail.Materials.Where(static m => m.Loaded && m.Shader.Length > 0).Select(static m => m.Shader)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();

        var testClip = StartClip.Choose(detail.Clips, catalog.DefaultClipOverride(hero.Id));
        double? seconds = null;
        long? bytes = null;
        string? packageFolder = null;
        PackageCheck? package = null;

        if (testClip is null)
        {
            errors.Add(new DoctorProblem(FailureKind.BrokenRelationship, "No clip could be loaded, so nothing was test-exported."));
        }
        else
        {
            try
            {
                var request = new ExportRequest(hero.Id, [testClip.Path], Path.Combine(exportFolder, hero.Id), Overwrite: true);
                var result = exporter.Export(request, detail, new Progress<JobProgress>(), ct);
                seconds = result.Elapsed.TotalSeconds;
                bytes = result.TotalBytes;
                packageFolder = result.PackageFolder;
                package = PackageValidator.Check(result.PackageFolder);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                var failure = e as AssetFailureException ?? new AssetFailureException(FailureKind.ExportConversion, hero.ModelPath ?? hero.Id, e.Message, e);
                errors.Add(new DoctorProblem(failure.Kind, $"Test export of {testClip.Name}: {failure.Message}"));
            }
        }

        return new DoctorHero(hero.Id, detail.Hero.Name, hero.ModelPath, modelCrc, detail.BoneCount, loadedClips.Count,
            loadedClips.Count(static c => c.Additive), missingClips,
            string.Join(", ", detail.Weapon.Parts.Select(static p => p.ToString())), detail.Weapon.Confidence, detail.Weapon.Explanation,
            detail.Materials.Count, shaders, missingTextures, testClip?.GltfName, seconds, bytes, package, packageFolder, errors);
    }
}
