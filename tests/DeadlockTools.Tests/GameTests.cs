using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Source2.Textures;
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

    /// <summary>
    /// What a hero carries besides the weapon lies at the feet in the A pose. Mo and Krill climb apart just as far, and
    /// Graves's jar is the nearest miss.
    /// </summary>
    [TestCase("hero_atlas", "book_model")]
    [TestCase("hero_vampirebat", "umbrella")]
    [TestCase("hero_nurse", "nurse_model:nurse_bag, nurse_model:nurse_bag_eye")]
    [TestCase("hero_ratking", "ratking_minion0_model, ratking_minion1_model, ratking_minion2_model")]
    [TestCase("hero_krill", "")]
    [TestCase("hero_necro", "")]
    [TestCase("hero_haze", "")]
    public void HeldItemsAreFoundByTheirWayFromTheFeet(string heroId, string expected)
    {
        var hero = new HeroCatalog(Session).Load(heroId);
        var shown = hero.Meshes.Where(static m => m.VisibleByDefault).Select(static m => m.Name).ToHashSet();
        Assert.That(string.Join(", ", hero.HeldItems.Where(p => shown.Contains(p.Mesh))), Is.EqualTo(expected));
    }

    [Test]
    public void HazeIsTheReferenceHero()
    {
        var detail = new HeroCatalog(Session).Load("hero_haze");

        Assert.That(detail.Hero.Name, Is.EqualTo("Haze"));
        Assert.That(detail.BoneCount, Is.GreaterThan(50));
        Assert.That(detail.Clips.Count(static c => c.Loaded), Is.GreaterThan(100));
        Assert.That(detail.Clips.Select(static c => c.Name), Does.Contain("weapon_stand_idle").And.Contain("weapon_run_n").And.Contain("jump_ground"));
        // The idle repeats by itself, the run as part of a blend, the jump not at all.
        Assert.That(detail.Clips.Where(static c => c.Name is "weapon_stand_idle" or "weapon_run_n" or "jump_ground").Where(static c => c.Loops).Select(static c => c.Name), Is.EquivalentTo(new[] { "weapon_stand_idle", "weapon_run_n" }));
        Assert.That(detail.Clips.Select(static c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(), Is.EqualTo(detail.Clips.Count), "clips are unique by path");
        Assert.That(detail.Weapon.Confidence, Is.EqualTo(WeaponConfidence.High));
        Assert.That(detail.Weapon.Meshes, Has.Count.EqualTo(2), "Haze carries two guns");
        Assert.That(detail.Materials.All(static m => m.Loaded), Is.True);
    }

    [Test]
    public void HazeEssentialsCoverIdleRunAndJump()
    {
        var catalog = new HeroCatalog(Session);
        var detail = catalog.Load("hero_haze");
        var names = ClipPresets.Essentials(detail.Clips, catalog.DefaultClipOverride("hero_haze")).Select(static c => c.Name).ToList();

        Assert.That(names[0], Is.EqualTo("weapon_stand_idle"));
        Assert.That(names, Does.Contain("weapon_run_n").And.Contain("jump_ground"));
    }

    [Test]
    public void EveryReleasedHeroHasACardImage()
    {
        var images = new PanoramaImages(Session);
        var heroes = new HeroCatalog(Session).List().Where(static h => h.IsReleased).ToList();

        Assert.That(heroes.Where(h => h.CardImage is null || images.Checksum(h.CardImage) is null).Select(static h => h.Id), Is.Empty);

        var png = images.ReadPng(heroes.Single(static h => h.Id == "hero_haze").CardImage!, maxHeight: 256);
        Assert.That(png.Take(4), Is.EqualTo(new byte[] { 0x89, 0x50, 0x4E, 0x47 }), "PNG signature");
    }

    [Test]
    public void EveryReleasedHeroHasAHandLetteredNameAndBackgroundArt()
    {
        var images = new PanoramaImages(Session);
        var catalog = new HeroCatalog(Session);
        var heroes = catalog.List().Where(static h => h.IsReleased).ToList();

        Assert.That(catalog.ArtProblem, Is.Null);
        Assert.That(heroes.Where(h => h.BackgroundImage is null || images.Checksum(h.BackgroundImage) is null).Select(static h => h.Id), Is.Empty,
            "background art named by the hero background stylesheet and present in pak01");

        var unreadable = new List<string>();
        foreach (var hero in heroes)
        {
            try
            {
                var name = images.ReadVector(hero.NameImage ?? throw new InvalidOperationException("no m_strLogoImageEnglish"));
                if (name.Paths.Count == 0 || name.Width <= 0)
                {
                    unreadable.Add($"{hero.Id}: empty");
                }
            }
            catch (Exception e) when (e is AssetFailureException or InvalidOperationException)
            {
                unreadable.Add($"{hero.Id}: {e.Message}");
            }
        }

        Assert.That(unreadable, Is.Empty, "hand-lettered names the app draws itself");
        // Not every background follows the hero id: Abrams' record is hero_atlas.
        Assert.That(heroes.Single(static h => h.Id == "hero_atlas").BackgroundImage, Is.EqualTo("panorama/images/heroes/backgrounds/abrams_bg_psd.vtex"));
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

    /// <summary>
    /// A fake patch: after a first scan, one of Haze's clip checksums is changed in the database. The next scan
    /// must report that clip as modified and read Haze again, and no other hero.
    /// </summary>
    [Test]
    public void IndexRereadsOnlyTheHeroAPatchTouches()
    {
        var db = Path.Combine(Path.GetTempPath(), $"dt-index-{Guid.NewGuid():N}.db");
        try
        {
            string clip;
            using (var store = DeadlockTools.Core.Index.IndexStore.Open(db))
            {
                var first = new DeadlockTools.Source2.Index.AssetIndex(Session, store).Refresh(new Progress<JobProgress>(), CancellationToken.None);
                Assert.That(first.FirstScan, Is.True);
                Assert.That(first.EntryCount, Is.GreaterThan(100_000));
                Assert.That(store.LoadHeroes().Values.Count(static h => h.Released), Is.GreaterThanOrEqualTo(42));
                clip = store.LoadHeroes()["hero_haze"].Dependencies.First(static d => d.EndsWith("weapon_stand_idle.vnmclip_c", StringComparison.Ordinal));
            }

            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "update entries set crc = crc + 1 where path = $p";
                command.Parameters.AddWithValue("$p", clip);
                Assert.That(command.ExecuteNonQuery(), Is.EqualTo(1));
            }

            using (var store = DeadlockTools.Core.Index.IndexStore.Open(db))
            {
                var second = new DeadlockTools.Source2.Index.AssetIndex(Session, store).Refresh(new Progress<JobProgress>(), CancellationToken.None);
                Assert.That(second.FirstScan, Is.False);
                Assert.That(second.Changes.Select(static c => (c.Path, c.Change)), Is.EqualTo(new[] { (clip, DeadlockTools.Core.Index.ChangeKind.Modified) }));
                Assert.That(second.HeroesReindexed, Is.EqualTo(1));
                Assert.That(second.Heroes.Single().HeroId, Is.EqualTo("hero_haze"));
                Assert.That(second.Heroes.Single().What, Is.EqualTo("1 clip modified"));
            }
        }
        finally
        {
            foreach (var file in new[] { db, db + "-wal", db + "-shm" }.Where(File.Exists))
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>
    /// Doctor's pass on Sinclair, whose clip paths are the longest: the test export is rigged, and every name in
    /// the package, the start clip included, fits Blender's 63 bytes.
    /// </summary>
    [Test]
    public void DoctorPassOnTheHeroWithTheLongestClipNames()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"dt-doctor-{Guid.NewGuid():N}");
        try
        {
            var run = new DeadlockTools.Source2.Doctor.DoctorRunner(Session, null).Run(folder, ["hero_magician"], null, new Progress<JobProgress>(), CancellationToken.None);
            var hero = run.Heroes.Single();

            Assert.That(hero.Errors, Is.Empty);
            Assert.That(hero.Package!.Problems, Is.Empty);
            Assert.That(hero.Package.Rigged, Is.True);
            Assert.That(hero.MissingTextures, Is.Empty);
            Assert.That(hero.TestClip, Does.EndWith("weapon_stand_idle"));

            var manifest = PackageManifest.FromJson(File.ReadAllText(Path.Combine(hero.PackageFolder!, PackageManifest.FileName)));
            Assert.That(manifest.StartClip, Is.EqualTo(manifest.Clips.Single().GltfName));
            Assert.That(DeadlockTools.Core.Clips.ClipNames.Bytes(manifest.StartClip!), Is.LessThanOrEqualTo(DeadlockTools.Core.Clips.ClipNames.BlenderNameBytes));
            Assert.That(manifest.Clips.Single().Path, Does.StartWith("models/heroes_staging/magician_v2/dmx/animation/ag2/"), "the full path stays in the manifest");
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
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
