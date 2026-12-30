using System.Text.Json.Nodes;
using DeadlockTools.Core;
using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Index;
using DeadlockTools.Core.Props;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Models;
using DeadlockTools.Source2.Props;
using DeadlockTools.Source2.Vpk;
using DeadlockTools.Source2.Weapons;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>Props as the installed game has them. Set DEADLOCK_TOOLS_GAME_DIR to run these.</summary>
[Category("RequiresGame")]
public class PropGameTests
{
    private GameSession? session;
    private PropCatalog? props;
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
        props = new PropCatalog(session);
        temp = Directory.CreateTempSubdirectory("dt-props-").FullName;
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
    public void TheListHasEveryGroupAndNoNameTwice()
    {
        var list = props!.List();
        Assert.That(list.Select(static p => p.Kind).Distinct(), Is.EquivalentTo(Enum.GetValues<PropKind>()));
        Assert.That(list.Select(static p => p.Name), Is.Unique);
        Assert.That(list.Select(static p => p.Id), Is.Unique);
        Assert.That(list.Count(static p => p.NameIsOfficial), Is.GreaterThan(15), "the game's own names are read");
        Assert.That(list.Where(static p => p.Name.Contains('#', StringComparison.Ordinal)), Is.Empty, "no unresolved token");
    }

    [Test]
    public void AbilitiesAndOldModelsCarryTheirHeroesNames()
    {
        var heroes = new HeroCatalog(session!).List();
        var items = props!.List().Where(static p => p.Kind == PropKind.HeroItems).ToList();
        var named = items.Where(i => heroes.Any(h => i.Name.StartsWith(h.Name + " ", StringComparison.Ordinal))).ToList();
        TestContext.Out.WriteLine($"{items.Count} things of heroes, {named.Count} with a hero's name");
        Assert.That(named, Has.Count.GreaterThan(items.Count / 2));

        var models = heroes.Select(static h => h.ModelPath).ToHashSet();
        Assert.That(items.Where(i => models.Contains(i.ModelPath)), Is.Empty, "heroes stay on their own page");
    }

    /// <summary>Rat King's armour has every piece off by default: the game puts them on one by one.</summary>
    [Test]
    public void AModelWithAllPartsOffShowsThemAll()
    {
        var details = props!.List().Where(static p => p.Kind == PropKind.HeroItems).Select(p => props.Load(p)).ToList();
        // A few shapes of effects have no mesh in the game at all.
        Assert.That(details.Where(static d => d.Meshes.Count > 0 && !d.Meshes.Any(static m => m.VisibleByDefault)).Select(static d => d.Hero.Id), Is.Empty);
    }

    [Test]
    public void ACreatureExportsRiggedWithItsClips()
    {
        // The first creature with an official name: which ones exist is the game's business.
        var creature = props!.List().First(static p => p is { Kind: PropKind.Creatures, NameIsOfficial: true });
        var detail = props.Load(creature);
        Assert.That(detail.Hero.Kind, Is.EqualTo(AssetKind.Prop));
        Assert.That(detail.BoneCount, Is.GreaterThan(1));
        Assert.That(detail.Clips, Is.Not.Empty);

        var manifest = Export(creature, []);
        Assert.That(manifest.Kind, Is.EqualTo(AssetKind.Prop));
        Assert.That(manifest.Clips, Has.Count.EqualTo(detail.Clips.Count(static c => c.Loaded)));
        Assert.That(manifest.StartClip, Is.Not.Null);
        Assert.That(manifest.Warnings.Where(static w => w.Contains("eapon", StringComparison.Ordinal)), Is.Empty, "a creature is not searched for a weapon");
    }

    /// <summary>Most weapons are part of the hero's model, so they are props only once the heroes have been read.</summary>
    [Test]
    public void EveryHerosWeaponAndHeldItemsAreProps()
    {
        var heroes = new HeroCatalog(session!, OverridesFile.Load(Path.Combine(ArchitectureTests.RepoRoot(), "data", "overrides.json")));
        var catalog = new PropCatalog(session!);
        var before = catalog.List().Select(static p => p.Id).ToHashSet();
        var released = heroes.List().Where(static h => h.IsReleased).ToList();
        catalog.UseIndex(released.Select(h =>
        {
            var detail = heroes.Load(h.Id);
            return new IndexedHero(h.Id, h.Name, h.ModelPath, true, detail.BoneCount, detail.Clips.Count, "", "", 0, null, DateTime.UtcNow, [], HeroThings.Of(detail));
        }));

        var list = catalog.List();
        var carried = list.Where(static p => p.CutOut is not null).ToList();
        TestContext.Out.WriteLine(string.Join("\n", carried.Select(static p => $"{p.Name}: {string.Join(", ", p.CutOut!.Parts)} \"{p.CutOut.GameName}\"")));
        Assert.That(list.Count, Is.EqualTo(before.Count + carried.Count));
        Assert.That(list.Select(static p => p.Name), Is.Unique);
        Assert.That(list.Select(static p => p.Id), Is.Unique);
        Assert.That(carried.Select(static p => p.CutOut!.HeroId).Distinct().Count(), Is.GreaterThan(released.Count * 9 / 10), "nearly every hero has a weapon to show");
        Assert.That(carried.Where(static p => p.Id.EndsWith("#weapon", StringComparison.Ordinal) && p.CutOut!.GameName is null).Select(static p => p.Name), Is.Empty, "the game's names of the weapons are read");
        Assert.That(carried.Count(static p => p.CutOut!.GameName is null), Is.GreaterThan(3), "things that are no weapon");
    }

    /// <summary>
    /// One thing whose hero keeps it in a mesh with the body (a gun), and one with a mesh of its own (an umbrella): only
    /// its own corners leave the hero's, all of them where the hero has them, on bones that still reach the root.
    /// </summary>
    [TestCase("heroes_wip/vampirebat/vampirebat#weapon")]
    [TestCase("heroes_wip/vampirebat/vampirebat#umbrella")]
    public void AThingCutOutOfAHeroStaysRigged(string id)
    {
        var detail = props!.Load(id);
        var hero = new HeroCatalog(session!).Load(props.Find(id).CutOut!.HeroId);
        Assert.That(detail.Clips, Has.Count.EqualTo(hero.Clips.Count));
        Assert.That(detail.BoneCount, Is.InRange(2, hero.BoneCount / 2));
        Assert.That(detail.Materials.Count, Is.InRange(1, hero.Materials.Count / 2));

        var clip = StartClip.Choose(detail.Clips, null)!;
        var manifest = Export(props.Find(id), [clip.Path]);
        Assert.That(manifest.Clips.Single().Path, Is.EqualTo(clip.Path));
        Assert.That(manifest.Materials.Select(static m => m.Path), Is.EquivalentTo(detail.Materials.Select(static m => m.Path)));

        var folder = Path.Combine(temp, GltfPackageExporter.PackageFolderName(detail.Hero.Name, session!.Install.Build));
        var gltf = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, manifest.Gltf)))!;
        Assert.That(gltf["skins"]![0]!["joints"]!.AsArray(), Has.Count.EqualTo(detail.BoneCount));
        Assert.That(gltf["nodes"]!.AsArray().Select(static n => (string)n!["name"]!), Does.Contain(detail.RootBones[0]));
        var pictures = Directory.GetFiles(folder, "*.png").Select(static f => Path.GetFileName(f)).ToList();
        Assert.That(pictures, Is.EquivalentTo(gltf["images"]!.AsArray().Select(static i => Uri.UnescapeDataString((string)i!["uri"]!)).Distinct()), "the hero's other pictures are gone");

        using var model = LoadedModel.Load(session, detail.Hero.ModelPath!);
        var parts = detail.OnlyParts!;
        var corners = SkinWeightReader.Read(model).SelectMany(m => m.Sections.Where(s => parts.Any(p => p.Has(m.MeshName, s.Material)))).Sum(static s => s.VertexCount);
        var written = gltf["meshes"]!.AsArray().SelectMany(static m => m!["primitives"]!.AsArray()).Select(static p => (int)p!["attributes"]!["POSITION"]!).Distinct().Sum(a => (int)gltf["accessors"]![a]!["count"]!);
        Assert.That(written, Is.EqualTo(corners));
    }

    [Test]
    public void AThingTheHeroDoesNotCarryIsNotFound() =>
        Assert.That(() => props!.Load("heroes_wip/vampirebat/vampirebat#violin"), Throws.InstanceOf<AssetFailureException>());

    [Test]
    public void ACrateExportsAsAPlainMesh()
    {
        var plain = props!.List().Where(static p => p.Kind == PropKind.Breakables).First(p => props.Load(p).BoneCount == 0);
        var manifest = Export(plain, []);
        Assert.That(manifest.Clips, Is.Empty);
        Assert.That(manifest.Meshes, Is.Not.Empty);
    }

    /// <summary>For the Unreal and Unity tests: a crate, jar or vase, whichever the game lists first without bones.</summary>
    internal static ExportResult ExportOneWithoutSkeleton(GameSession session, GltfPackageExporter exporter, string folder)
    {
        var catalog = new PropCatalog(session);
        var plain = catalog.List().Where(static p => p.Kind == PropKind.Breakables).First(p => catalog.Load(p).BoneCount == 0);
        return exporter.Export(new ExportRequest(plain.Id, [], folder, Kind: AssetKind.Prop), new Progress<JobProgress>(), CancellationToken.None);
    }

    private PackageManifest Export(PropSummary prop, IReadOnlyList<string> clips)
    {
        var exporter = new GltfPackageExporter(session!, new HeroCatalog(session!), props: props);
        var result = exporter.Export(new ExportRequest(prop.Id, clips, temp, Overwrite: true, Kind: AssetKind.Prop), new Progress<JobProgress>(), CancellationToken.None);
        var check = PackageValidator.Check(result.PackageFolder);
        TestContext.Out.WriteLine($"{prop.Name}: {check.Joints} joints, {check.Animations} clips, {check.Images} images in {result.Elapsed.TotalSeconds:0.0} s");
        Assert.That(check.Problems, Is.Empty);
        return PackageManifest.FromJson(File.ReadAllText(result.ManifestPath));
    }
}
