using System.Text.Json.Nodes;
using DeadlockTools.Core;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Maps;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Maps;
using DeadlockTools.Source2.Vpk;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>Maps as the installed game has them. Set DEADLOCK_TOOLS_GAME_DIR to run these.</summary>
[Category("RequiresGame")]
public class MapGameTests
{
    private GameSession? session;
    private MapCatalog? maps;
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
        maps = new MapCatalog(session);
        temp = Directory.CreateTempSubdirectory("dt-maps-").FullName;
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
    public void EveryMapIsListedOnce()
    {
        var list = maps!.List();
        Assert.That(list, Is.Not.Empty);
        Assert.That(list.Select(static m => m.Name), Is.Unique);
        Assert.That(list.Select(m => maps.Find(m.Name).Id), Is.EqualTo(list.Select(static m => m.Id)));
    }

    [Test]
    public void AMapWithAMinimapShowsItOnWholeSquares()
    {
        // Which maps have a minimap is the game's business; the one that is played on must.
        var overviews = maps!.List().Select(m => (Map: m, Overview: maps.Overview(m))).Where(static o => o.Overview is not null).ToList();
        Assert.That(overviews, Is.Not.Empty);
        foreach (var (map, overview) in overviews)
        {
            TestContext.Out.WriteLine($"{map.Name}: {overview!.Squares.First} to {overview.Squares.Last}, {overview.Picture.Length / 1024} KB");
            Assert.That(overview.East, Is.GreaterThan(overview.West));
            Assert.That(overview.North, Is.GreaterThan(overview.South));
            Assert.That(overview.Picture.Take(4), Is.EqualTo(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }));
        }
    }

    [Test]
    public void AMapWithoutAMinimapIsDrawnFromAbove()
    {
        // The smallest one, for speed.
        var map = maps!.List().Where(m => maps.Overview(m) is null).MinBy(static m => m.ArchiveBytes)!;
        var view = MapCatalog.TopView(map, new Progress<JobProgress>(), CancellationToken.None, height: 256);

        TestContext.Out.WriteLine($"{map.Name}: {view.Squares.First} to {view.Squares.Last}, {view.Picture.Length / 1024} KB");
        Assert.That(view.InColor);
        Assert.That(view.Picture.Skip(8).Take(4), Is.EqualTo("WEBP"u8.ToArray()));
        Assert.That(view.Picture, Has.Length.GreaterThan(3000), "something is drawn");
        Assert.That(view.East - view.West, Is.EqualTo(view.North - view.South));
        Assert.That(view.West % MapRules.SquareSize, Is.Zero);
    }

    [Test]
    public void AFewSquaresExportAsAPartWithNothingMissing()
    {
        var map = maps!.List().First(m => maps.Overview(m) is not null);
        var request = new ExportRequest(map.Id, [], temp, Kind: AssetKind.Map, NoClips: true, TextureSize: 256, Squares: new HashSet<MapSquare> { new(0, 0) });
        var result = new GltfPackageExporter(session!, new HeroCatalog(session!), maps: maps).Export(request, new Progress<JobProgress>(), CancellationToken.None);

        var check = PackageValidator.Check(result.PackageFolder);
        TestContext.Out.WriteLine($"{Path.GetFileName(result.PackageFolder)}: {check.MeshNodes} objects, {check.Images} images in {result.Elapsed.TotalSeconds:0.0} s");
        Assert.That(check.Problems, Is.Empty);
        Assert.That(check.Skins, Is.Zero);

        var manifest = PackageManifest.FromJson(File.ReadAllText(result.ManifestPath));
        Assert.That(manifest.Kind, Is.EqualTo(AssetKind.Map));
        Assert.That(manifest.Clips, Is.Empty);
        Assert.That(manifest.Meshes, Is.Not.Empty);
        Assert.That(manifest.Meshes.Select(static m => m.SourceName), Does.Not.Contain("backdrop"), "the skyline belongs to the whole map");
        Assert.That(Path.GetFileName(result.PackageFolder), Is.EqualTo(MapCatalog.PackageFolderName(map, request.Squares, session!.Install.Build)));
        Assert.That(MapCatalog.PackageFolderName(map, null, 1), Is.Not.EqualTo(MapCatalog.PackageFolderName(map, request.Squares, 1)), "a part does not replace the whole map");

        // Everything that was taken touches the ground of the square: metres, x east (glTF z), y north (glTF x).
        var gltf = JsonNode.Parse(File.ReadAllText(Path.Combine(result.PackageFolder, manifest.Gltf)))!;
        var size = MapRules.SquareSize * 0.0254f;
        foreach (var mesh in gltf["meshes"]!.AsArray())
        {
            var bounds = mesh!["primitives"]!.AsArray().Select(p => gltf["accessors"]![(int)p!["attributes"]!["POSITION"]!]!).ToList();
            Assert.That(bounds.Min(static b => (float)b["min"]![0]!), Is.LessThanOrEqualTo(size + 0.01f), (string?)mesh["name"]);
            Assert.That(bounds.Max(static b => (float)b["max"]![0]!), Is.GreaterThanOrEqualTo(-0.01f), (string?)mesh["name"]);
            Assert.That(bounds.Min(static b => (float)b["min"]![2]!), Is.LessThanOrEqualTo(size + 0.01f), (string?)mesh["name"]);
            Assert.That(bounds.Max(static b => (float)b["max"]![2]!), Is.GreaterThanOrEqualTo(-0.01f), (string?)mesh["name"]);
        }
    }
}
