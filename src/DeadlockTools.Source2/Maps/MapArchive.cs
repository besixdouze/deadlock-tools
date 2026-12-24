using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Maps;
using DeadlockTools.Source2.Vpk;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.IO;

namespace DeadlockTools.Source2.Maps;

/// <summary>
/// One open map archive, with pak01 behind it for the models and materials the map shares with the rest of the game.
/// Its loader opens pak01 itself, so disposing a map never closes the session's archive. Read-only.
/// </summary>
internal sealed class MapArchive : IDisposable
{
    private readonly Package package;

    private MapArchive(MapSummary map, Package package, GameFileLoader loader)
    {
        Map = map;
        this.package = package;
        Loader = loader;
    }

    public MapSummary Map { get; }

    public GameFileLoader Loader { get; }

    public static string WorldFile(string id) => $"maps/{id}/world.vwrld";

    public static MapArchive Open(MapSummary map, ILogger? logger = null)
    {
        var package = new Package();
        try
        {
            package.Read(map.ArchivePath);
            return new MapArchive(map, package, new GameFileLoader(package, map.ArchivePath, logger ?? NullLogger.Instance));
        }
        catch (Exception e) when (e is not AssetFailureException)
        {
            package.Dispose();
            throw Resources.Classify(e, map.ArchivePath, "Could not open the map archive");
        }
    }

    /// <summary>Loads a compiled resource, or null when neither the map nor pak01 has it.</summary>
    public Resource? TryLoad(string path)
    {
        try
        {
            return Loader.LoadFileCompiled(path);
        }
        catch (Exception e)
        {
            throw Resources.Classify(e, path, "Could not parse");
        }
    }

    public Resource Load(string path) =>
        TryLoad(path) ?? throw new AssetFailureException(FailureKind.MissingDependency, path, $"{path} is in neither {Path.GetFileName(Map.ArchivePath)} nor pak01.");

    public void Dispose()
    {
        Loader.Dispose();
        package.Dispose();
    }
}
