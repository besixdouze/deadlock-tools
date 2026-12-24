using System.Globalization;

namespace DeadlockTools.Core.Maps;

/// <summary>A map of the game: one archive in <c>game/citadel/maps</c>.</summary>
/// <param name="Id">The archive's name without its extension, e.g. <c>dl_midtown</c>.</param>
/// <param name="Name">The ID made readable. The game has no official map names in its text files.</param>
/// <param name="ArchiveBytes">Size of the archive on disk, a hint of how large the map is.</param>
public sealed record MapSummary(string Id, string Name, string ArchivePath, long ArchiveBytes);

/// <summary>A picture of a map from above, and the ground it covers in game units. North (y) is up.</summary>
/// <param name="Picture">A PNG or WebP file.</param>
/// <param name="InColor">Drawn from the map's geometry. Otherwise it is the game's minimap: a plan, black with see-through buildings.</param>
public sealed record MapOverview(byte[] Picture, float West, float South, float East, float North, bool InColor)
{
    /// <summary>The squares the picture covers, whole or in part.</summary>
    public (MapSquare First, MapSquare Last) Squares => new MapGround(West, South, East, North).Squares;
}

/// <summary>A piece of ground, in game units.</summary>
public readonly record struct MapGround(float West, float South, float East, float North)
{
    /// <summary>The squares it lies on, whole or in part.</summary>
    public (MapSquare First, MapSquare Last) Squares => (
        MapRules.SquareOf(West, South),
        new MapSquare((int)MathF.Ceiling(East / MapRules.SquareSize) - 1, (int)MathF.Ceiling(North / MapRules.SquareSize) - 1));

    /// <summary>The smallest block of whole squares, as many across as up, with all of both in it.</summary>
    public MapGround With(MapGround other)
    {
        var ((first, last), (otherFirst, otherLast)) = (Squares, other.Squares);
        return Block(
            new MapSquare(Math.Min(first.X, otherFirst.X), Math.Min(first.Y, otherFirst.Y)),
            new MapSquare(Math.Max(last.X, otherLast.X), Math.Max(last.Y, otherLast.Y)));
    }

    /// <summary>The smallest block of whole squares, as many across as up, that has both of these in it.</summary>
    public static MapGround Block(MapSquare first, MapSquare last)
    {
        var side = Math.Max(last.X - first.X, last.Y - first.Y) + 1;
        return Block(new MapSquare(first.X - ((side - (last.X - first.X + 1)) / 2), first.Y - ((side - (last.Y - first.Y + 1)) / 2)), side);
    }

    /// <param name="first">The square in the south-west corner.</param>
    /// <param name="side">How many squares across, and as many up.</param>
    public static MapGround Block(MapSquare first, int side) =>
        new(first.X * MapRules.SquareSize, first.Y * MapRules.SquareSize, (first.X + side) * MapRules.SquareSize, (first.Y + side) * MapRules.SquareSize);

    /// <summary>
    /// The smallest block of whole squares, as many across as up, around every square that holds at least
    /// <paramref name="share"/> of everything. A few stray pieces far away would otherwise make the map a dot.
    /// </summary>
    public static MapGround Around(IReadOnlyDictionary<MapSquare, long> amounts, double share)
    {
        var least = amounts.Values.Sum() * share;
        var kept = amounts.Where(a => a.Value > 0 && a.Value >= least).Select(static a => a.Key).ToList();
        if (kept.Count == 0)
        {
            throw new ArgumentException("There is nothing to go around.", nameof(amounts));
        }

        return Block(new MapSquare(kept.Min(static s => s.X), kept.Min(static s => s.Y)), new MapSquare(kept.Max(static s => s.X), kept.Max(static s => s.Y)));
    }
}

/// <summary>One square of the grid a map is cut into, counted from the map's origin.</summary>
public readonly record struct MapSquare(int X, int Y);

/// <summary>The parts of a map export that need no game file.</summary>
public static class MapRules
{
    /// <summary>The prefix the game gives the maps that are played on.</summary>
    private const string Prefix = "dl_";

    /// <summary>The longest side a map's pictures are written at, unless the user asks otherwise.</summary>
    public const int DefaultTextureSize = 1024;

    /// <summary>The choices the app offers. 0 keeps the game's own size.</summary>
    public static IReadOnlyList<int> TextureSizes { get; } = [512, DefaultTextureSize, 2048, 0];

    /// <summary>The edge of one square of the grid a map is cut into, in game units (inches): about 46 metres.</summary>
    public const float SquareSize = 1792f;

    /// <summary><c>dl_midtown</c> is Midtown, <c>new_player_basics</c> is New Player Basics.</summary>
    public static string NameOf(string id)
    {
        var bare = id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && id.Length > Prefix.Length ? id[Prefix.Length..] : id;
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(bare.Replace('_', ' ').Trim());
    }

    /// <summary>The square of the grid a point is in.</summary>
    public static MapSquare SquareOf(float x, float y) => new((int)MathF.Floor(x / SquareSize), (int)MathF.Floor(y / SquareSize));

    /// <summary>Whether something that covers this ground reaches into one of the squares.</summary>
    public static bool Reaches(float west, float south, float east, float north, IReadOnlySet<MapSquare> squares)
    {
        var first = SquareOf(west, south);
        var last = SquareOf(east, north);
        // Sheets of water and sky span far more squares than anyone picks.
        if ((long)(last.X - first.X + 1) * (last.Y - first.Y + 1) > squares.Count)
        {
            return squares.Any(s => s.X >= first.X && s.X <= last.X && s.Y >= first.Y && s.Y <= last.Y);
        }

        for (var y = first.Y; y <= last.Y; y++)
        {
            for (var x = first.X; x <= last.X; x++)
            {
                if (squares.Contains(new MapSquare(x, y)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Reads <c>-2..1,0..3</c>: the squares from -2 to 1 going east and from 0 to 3 going north. <c>2,3</c> is one square.</summary>
    /// <returns>Null when the text says something else.</returns>
    public static IReadOnlySet<MapSquare>? ParseSquares(string text)
    {
        var sides = text.Split(',');
        if (sides.Length != 2 || Range(sides[0]) is not { } x || Range(sides[1]) is not { } y)
        {
            return null;
        }

        return Enumerable.Range(x.First, x.Last - x.First + 1)
            .SelectMany(column => Enumerable.Range(y.First, y.Last - y.First + 1).Select(row => new MapSquare(column, row)))
            .ToHashSet();

        static (int First, int Last)? Range(string side)
        {
            var ends = side.Split("..");
            return ends.Length <= 2
                && int.TryParse(ends[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var first)
                && int.TryParse(ends[^1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var last)
                && first <= last && first >= -MaxSquare && last <= MaxSquare ? (first, last) : null;
        }
    }

    private const int MaxSquare = 100;

    /// <summary>
    /// How often a picture must be halved so that its longest side fits the limit, without going past its smallest
    /// stored size. 0 means the full picture.
    /// </summary>
    public static int HalvingsFor(int width, int height, int limit, int storedSizes)
    {
        if (limit <= 0)
        {
            return 0;
        }

        var level = 0;
        while (Math.Max(width >> level, height >> level) > limit && level + 1 < storedSizes)
        {
            level++;
        }

        return level;
    }
}
