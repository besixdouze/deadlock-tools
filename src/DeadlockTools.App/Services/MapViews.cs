using System.Globalization;
using DeadlockTools.Core.Cache;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Maps;
using DeadlockTools.Source2.Maps;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>
/// The maps in colour from above. The game has no such pictures, so each is drawn once from the map's geometry and kept
/// in the image cache until the game is updated.
/// </summary>
public sealed class MapViews(GameService game, ImageCache cache, ILoggerFactory loggers)
{
    private const int Pixels = 2048;

    /// <summary>Raise this when the pictures themselves change, so older ones are drawn again.</summary>
    private const int Look = 1;

    private readonly ILogger logger = loggers.CreateLogger("maps");

    /// <summary>The start of a map's key. After it comes what the picture shows: the first square, and how many across.</summary>
    private static string KeyStart(MapSummary map) => $"map{Look}-{map.Id.ToLowerInvariant()}-";

    private string KeyOf(MapSummary map) => ImageCache.Key($"map{Look}-{map.Id}", (uint)(game.State.Install?.Build ?? 0), Pixels);

    /// <returns>Null when it has to be drawn.</returns>
    public Task<MapOverview?> TryReadAsync(MapSummary map, CancellationToken ct) => Task.Run(() =>
    {
        try
        {
            foreach (var key in cache.Keys(KeyOf(map) + "."))
            {
                if (GroundOf(key) is { } ground && cache.TryRead(key) is { Length: > 0 } picture)
                {
                    return new MapOverview(picture, ground.West, ground.South, ground.East, ground.North, InColor: true);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "The picture of {Map} could not be read from the cache", map.Id);
        }

        return null;
    }, ct);

    /// <summary>Draws it, which takes from seconds to a minute.</summary>
    public Task<MapOverview> DrawAsync(MapSummary map, IProgress<JobProgress> progress, CancellationToken ct) => Task.Run(() =>
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        MapOverview view;
        try
        {
            view = MapCatalog.TopView(map, progress, ct, Pixels);
        }
        finally
        {
            // It leaves gigabytes behind that .NET would otherwise keep until something else needs them.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }

        logger.LogInformation("{Map} drawn from above in {Seconds:0.0} s, {Size} KB", map.Name, watch.Elapsed.TotalSeconds, view.Picture.Length / 1024);
        var key = string.Create(CultureInfo.InvariantCulture, $"{KeyOf(map)}.{view.Squares.First.X}_{view.Squares.First.Y}_{view.Squares.Last.X - view.Squares.First.X + 1}.webp");
        try
        {
            cache.Write(key, view.Picture);
            foreach (var older in cache.Keys(KeyStart(map)).Where(k => k != key))
            {
                cache.Remove(older);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It still shows; it is drawn again next time.
            logger.LogWarning(e, "The picture of {Map} could not be kept", map.Id);
        }

        return view;
    }, ct);

    private static MapGround? GroundOf(string key)
    {
        var parts = key.Split('.')[^2].Split('_');
        return parts.Length == 3
            && int.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var x)
            && int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var y)
            && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var side)
            && side > 0 ? MapGround.Block(new MapSquare(x, y), side) : null;
    }
}
