using System.Text.Json.Nodes;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Vpk;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>
/// Structural checks against the user's own game files. Skipped unless DEADLOCK_TOOLS_GAME_DIR points at a
/// Deadlock install, so public CI never needs the game. Nothing here writes game content into the repository.
/// </summary>
[Category("RequiresGame")]
[NonParallelizable]
public class GameTests
{
    private GameSession? session;

    [OneTimeSetUp]
    public void OpenGame()
    {
        var folder = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_GAME_DIR");
        if (string.IsNullOrEmpty(folder))
        {
            Assert.Ignore("Set DEADLOCK_TOOLS_GAME_DIR to the Deadlock folder to run game tests.");
        }

        var install = new SteamGameLocator().Validate(folder);
        Assert.That(install.IsSuccess, Is.True, install.Error);
        session = GameSession.Open(install.Value!);
    }

    [OneTimeTearDown]
    public void Close() => session?.Dispose();

    private GameSession Session => session!;

    [Test]
    public void HeroesHaveRecordsNamesAndModels()
    {
        var heroes = new HeroCatalog(Session).List();
        var released = heroes.Where(static h => h.IsReleased).ToList();

        Assert.That(released, Is.Not.Empty);
        Assert.That(released.Select(static h => h.Id), Does.Not.Contain("hero_base").And.Not.Contain("hero_targetdummy"));
        Assert.That(released.Where(static h => h.ModelPath is null), Is.Empty, "released heroes without a model");
        Assert.That(released.Where(static h => !h.NameIsLocalized).Select(static h => h.Id), Is.Empty, "released heroes without a display name");
    }

    [Test]
    public void HazeIsTheReferenceHero()
    {
        var detail = new HeroCatalog(Session).Load("hero_haze");

        Assert.That(detail.Hero.Name, Is.EqualTo("Haze"));
        Assert.That(detail.BoneCount, Is.GreaterThan(50));
        Assert.That(detail.Clips.Count(static c => c.Loaded), Is.GreaterThan(100));
        Assert.That(detail.Clips.Select(static c => c.Name), Does.Contain("weapon_stand_idle").And.Contain("weapon_run_n").And.Contain("jump_ground"));
        Assert.That(detail.Clips.Select(static c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(), Is.EqualTo(detail.Clips.Count), "clips are unique by path");
        Assert.That(detail.Weapon.Confidence, Is.EqualTo(WeaponConfidence.High));
        Assert.That(detail.Weapon.Meshes, Has.Count.EqualTo(2), "Haze carries two guns");
        Assert.That(detail.Materials.All(static m => m.Loaded), Is.True);
    }

    [Test]
    public void ExportWritesACompletePackage()
    {
        var output = Path.Combine(Path.GetTempPath(), "dt-tests-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var catalog = new HeroCatalog(Session);
            var exporter = new GltfPackageExporter(Session, catalog, new OverridesFile { LastTestedBuild = Session.Install.Build });
            var result = exporter.Export(
                new ExportRequest("hero_haze", ["weapon_stand_idle", "weapon_run_n", "jump_ground"], output),
                new Progress<JobProgress>(), CancellationToken.None);

            var manifest = PackageManifest.FromJson(File.ReadAllText(result.ManifestPath));
            Assert.That(manifest.Clips.Select(static c => c.ActionName), Is.EquivalentTo(new[] { "Haze | weapon_stand_idle", "Haze | weapon_run_n", "Haze | jump_ground" }));
            Assert.That(manifest.StartClip, Does.EndWith("weapon_stand_idle"));
            Assert.That(manifest.Weapon.Meshes, Has.Count.EqualTo(2));

            var gltf = JsonNode.Parse(File.ReadAllText(Path.Combine(result.PackageFolder, manifest.Gltf)))!;
            var animations = gltf["animations"]!.AsArray().Select(static a => (string)a!["name"]!).ToList();
            Assert.That(animations, Is.EquivalentTo(manifest.Clips.Select(static c => c.GltfName)));
            Assert.That(gltf["skins"]!.AsArray(), Has.Count.EqualTo(1));

            foreach (var image in gltf["images"]!.AsArray())
            {
                Assert.That(File.Exists(Path.Combine(result.PackageFolder, Uri.UnescapeDataString((string)image!["uri"]!))), Is.True);
            }

            Assert.That(Directory.GetFiles(result.PackageFolder, "*_physics.gltf"), Is.Empty);
            Assert.That(Directory.GetDirectories(output, ".*partial*"), Is.Empty, "no partial folder left behind");
            Assert.That(File.Exists(Path.Combine(result.PackageFolder, "report.md")), Is.True);
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, recursive: true);
            }
        }
    }

    [Test]
    public void CancelledExportLeavesNothing()
    {
        var output = Path.Combine(Path.GetTempPath(), "dt-tests-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using var cancel = new CancellationTokenSource();
            var catalog = new HeroCatalog(Session);
            var exporter = new GltfPackageExporter(Session, catalog);
            var progress = new CancelOnStep("Creating mesh", cancel);

            Assert.That(() => exporter.Export(new ExportRequest("hero_haze", ["weapon_stand_idle"], output), progress, cancel.Token),
                Throws.InstanceOf<OperationCanceledException>());
            Assert.That(Directory.Exists(output) ? Directory.GetFileSystemEntries(output) : [], Is.Empty);
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, recursive: true);
            }
        }
    }

    [Test]
    public void UnknownClipIsABrokenRelationship()
    {
        var exporter = new GltfPackageExporter(Session, new HeroCatalog(Session));
        var error = Assert.Throws<DeadlockTools.Core.Diagnostics.AssetFailureException>(() =>
            exporter.Export(new ExportRequest("hero_haze", ["no_such_clip"], Path.GetTempPath()), new Progress<JobProgress>(), CancellationToken.None));
        Assert.That(error!.Kind, Is.EqualTo(DeadlockTools.Core.Diagnostics.FailureKind.BrokenRelationship));
    }

    private sealed class CancelOnStep(string step, CancellationTokenSource cancel) : IProgress<JobProgress>
    {
        public void Report(JobProgress value)
        {
            if (value.Step.StartsWith(step, StringComparison.Ordinal))
            {
                cancel.Cancel();
            }
        }
    }
}
