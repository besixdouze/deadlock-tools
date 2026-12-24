using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Maps;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>The parts of map export that need no game: names, the grid, picture sizes.</summary>
public class MapRulesTests
{
    [TestCase("dl_midtown", "Midtown")]
    [TestCase("new_player_basics", "New Player Basics")]
    [TestCase("dl_", "Dl")]
    public void ANameComesFromTheArchive(string id, string name) => Assert.That(MapRules.NameOf(id), Is.EqualTo(name));

    [Test]
    public void SquaresCountFromTheOriginInBothDirections()
    {
        const float size = MapRules.SquareSize;
        Assert.That(MapRules.SquareOf(0, 0), Is.EqualTo(new MapSquare(0, 0)));
        Assert.That(MapRules.SquareOf(-1, size), Is.EqualTo(new MapSquare(-1, 1)));
        Assert.That(MapRules.SquareOf(-size, size - 1), Is.EqualTo(new MapSquare(-1, 0)));
    }

    [Test]
    public void AnOverviewKnowsTheSquaresItCovers()
    {
        const float size = MapRules.SquareSize;
        // Whole squares: the edge itself does not add a row of nothing.
        Assert.That(new MapOverview([], -6 * size, -6 * size, 6 * size, 6 * size, InColor: false).Squares, Is.EqualTo((new MapSquare(-6, -6), new MapSquare(5, 5))));
        Assert.That(new MapOverview([], -10, 0, size + 1, size, InColor: false).Squares, Is.EqualTo((new MapSquare(-1, 0), new MapSquare(1, 0))));
    }

    [Test]
    public void APieceIsTakenWhenItReachesIntoAPickedSquare()
    {
        const float size = MapRules.SquareSize;
        var picked = new HashSet<MapSquare> { new(1, 0), new(2, 0) };
        Assert.That(MapRules.Reaches(size - 10, 5, size + 10, 6, picked), Is.True, "over the edge");
        Assert.That(MapRules.Reaches(0, 0, size - 10, 10, picked), Is.False, "next to it");
        Assert.That(MapRules.Reaches(size * 1.5f, size + 1, size * 1.6f, size + 2, picked), Is.False, "north of it");
        Assert.That(MapRules.Reaches(-1e6f, -1e6f, 1e6f, 1e6f, picked), Is.True, "a sheet under everything");
        Assert.That(MapRules.Reaches(-1e6f, -1e6f, 0, 1e6f, picked), Is.False, "a sheet west of it");
    }

    [Test]
    public void SquaresReadFromTheCommandLine()
    {
        Assert.That(MapRules.ParseSquares("-2..1,0..3"), Has.Count.EqualTo(16));
        Assert.That(MapRules.ParseSquares("2,-3"), Is.EquivalentTo(new[] { new MapSquare(2, -3) }));
    }

    [TestCase("")]
    [TestCase("1")]
    [TestCase("1,2,3")]
    [TestCase("3..1,0")]
    [TestCase("a,b")]
    [TestCase("1..2..3,0")]
    [TestCase("-2147483648,0")]
    [TestCase("0..2000000,0..2000000")]
    public void NonsenseIsNoSquare(string text) => Assert.That(MapRules.ParseSquares(text), Is.Null);

    [TestCase(4096, 2048, 1024, 13, 2)]
    [TestCase(1024, 1024, 1024, 11, 0)]
    [TestCase(1, 1, 512, 1, 0)]
    [TestCase(4096, 4096, 512, 2, 1, Description = "no further than the game stores")]
    [TestCase(4096, 4096, 0, 13, 0, Description = "0 keeps the game's size")]
    public void PicturesAreHalvedUntilTheyFit(int width, int height, int limit, int stored, int halvings) =>
        Assert.That(MapRules.HalvingsFor(width, height, limit, stored), Is.EqualTo(halvings));

    [Test]
    public void TheDefaultSizeIsOneOfTheChoices() => Assert.That(MapRules.TextureSizes, Does.Contain(MapRules.DefaultTextureSize));

    [TestCase("0.1.1", false)]
    [TestCase("0.1.2", true)]
    [TestCase("0.2.0", true)]
    [TestCase(null, false)]
    [TestCase("newest", false)]
    public void OnlyANewEnoughAddonGetsMaps(string? version, bool knows) => Assert.That(BlenderImportOptions.KnowsMaps(version), Is.EqualTo(knows));
}
