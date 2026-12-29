using DeadlockTools.Core;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Props;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Props;
using DeadlockTools.Source2.Vpk;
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
