using DeadlockTools.Core;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Maps;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Textures;
using DeadlockTools.Source2.Vpk;
using ValvePak;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockTools.Source2.Maps;

/// <summary>The maps in <c>game/citadel/maps</c>. Each is an archive of its own; pak01 holds the materials and models they use.</summary>
public sealed class MapCatalog(GameSession session)
{
    private IReadOnlyList<MapSummary>? cached;

    /// <summary>Reads each archive's directory and nothing else. Largest first, which puts the map the game is played on first.</summary>
    public IReadOnlyList<MapSummary> List()
    {
        if (cached is not null)
        {
            return cached;
        }

        var folder = Path.Combine(session.Install.ContentFolder, "maps");
        if (!Directory.Exists(folder))
        {
            return cached = [];
        }

        return cached = [.. Directory.EnumerateFiles(folder, "*.vpk")
            .Where(HasScenery)
            .Select(static path => (Path: path, Id: Path.GetFileNameWithoutExtension(path)))
            .Select(static m => new MapSummary(m.Id, MapRules.NameOf(m.Id), m.Path, new FileInfo(m.Path).Length))
            .OrderByDescending(static m => m.ArchiveBytes)];
    }

    public MapSummary Find(string idOrName) =>
        List().FirstOrDefault(m => m.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase))
        ?? List().FirstOrDefault(m => m.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase))
        ?? throw new AssetFailureException(FailureKind.BrokenRelationship, idOrName, $"No map \"{idOrName}\". Run the maps command for the list.");

    /// <summary>The map as the export queue and the exporter take it.</summary>
    public static HeroSummary AsAsset(MapSummary map) =>
        new(map.Id, map.Name, NameIsLocalized: false, MapArchive.WorldFile(map.Id), DevelopmentState: null, Disabled: false, InDevelopment: false, WeaponAbility: null, Kind: AssetKind.Map);

    /// <summary>What an export of the map is called: a part does not take the whole map's place.</summary>
    internal static string PackageName(MapSummary map, IReadOnlySet<MapSquare>? squares) => squares is null ? map.Name : map.Name + " part";

    public static string PackageFolderName(MapSummary map, IReadOnlySet<MapSquare>? squares, int build) =>
        GltfPackageExporter.PackageFolderName(PackageName(map, squares), build);

    /// <summary>
    /// The minimap the game shows during a match, for the maps that have one: <c>materials/minimap/&lt;map&gt;.vmat</c> names
    /// its picture, and two <c>citadel_minimap_boundary</c> entities in the map mark the corners of what it shows.
    /// </summary>
    public MapOverview? Overview(MapSummary map, int maxHeight = 1024)
    {
        using var archive = MapArchive.Open(map);
        using var material = archive.TryLoad($"materials/minimap/{map.Id}.vmat");
        if (material?.DataBlock is not Material { } description || description.TextureParams.GetValueOrDefault("g_tColor") is not { } picture
            || MapReader.MinimapCorners(archive) is not { } corners)
        {
            return null;
        }

        return new MapOverview(new PanoramaImages(session).ReadPng(picture, maxHeight), corners.Low.X, corners.Low.Y, corners.High.X, corners.High.Y, InColor: false);
    }

    /// <summary>
    /// The map in colour from straight above, drawn from its geometry: the game has no such picture. Takes from seconds
    /// to a minute, so keep the result. It shows the same ground as the minimap where there is one.
    /// </summary>
    public static MapOverview TopView(MapSummary map, IProgress<JobProgress> progress, CancellationToken ct, int height = 2048)
    {
        using var archive = MapArchive.Open(map);
        return new MapTopView(archive).Draw(MapReader.MinimapCorners(archive), height, progress, ct);
    }

    /// <summary><c>start.vpk</c> is the empty world behind the main menu: a map without built scenery is not worth listing.</summary>
    private static bool HasScenery(string path)
    {
        try
        {
            using var package = new Package();
            package.Read(path);
            var id = Path.GetFileNameWithoutExtension(path);
            return package.FindEntry(MapArchive.WorldFile(id) + "_c") is not null
                && package.Entries!.TryGetValue("vmdl_c", out var models) && models.Count > 1;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
