using System.Numerics;
using DeadlockTools.Core.Maps;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class TopDownCanvasTests
{
    private const int Size = 64;

    private static readonly SurfacePicture Red = SurfacePicture.Plain(200, 0, 0);
    private static readonly SurfacePicture Green = SurfacePicture.Plain(0, 200, 0);
    private static readonly SurfacePicture Gray = SurfacePicture.Plain(120, 120, 120);

    /// <summary>64 x 64 units of ground, one pixel each.</summary>
    private static TopDownCanvas Canvas() => new(0, 0, Size, Size, Size, -1000, 1000);

    private static void Quad(TopDownCanvas canvas, float west, float south, float east, float north, float z, SurfacePicture surface, bool faceDown = false, float reach = 0f, Vector3? tint = null)
    {
        GroundCorner At(float x, float y) => new(new Vector3(x, y, z), Vector3.UnitZ, new Vector2(x, y) / Size, tint ?? Vector3.One);
        var (a, b, c, d) = (At(west, south), At(east, south), At(east, north), At(west, north));
        if (faceDown)
        {
            (b, d) = (d, b);
        }

        if (reach > 0f)
        {
            canvas.Cover(a, b, c, surface, reach);
            canvas.Cover(a, c, d, surface, reach);
        }
        else
        {
            canvas.Draw(a, b, c, surface);
            canvas.Draw(a, c, d, surface);
        }
    }

    /// <param name="x">East.</param>
    /// <param name="y">North.</param>
    private static (int R, int G, int B, int A) At(byte[] picture, int x, int y)
    {
        var i = (((Size - 1 - y) * Size) + x) * 4;
        return (picture[i], picture[i + 1], picture[i + 2], picture[i + 3]);
    }

    [Test]
    public void NorthIsUpAndEmptyGroundIsClear()
    {
        var canvas = Canvas();
        Quad(canvas, 0, 48, 16, 64, 0, Red);
        var picture = canvas.Finish();

        Assert.That(picture, Has.Length.EqualTo(Size * Size * 4));
        Assert.That(picture[3], Is.EqualTo(255), "the first pixel is the north-west corner");
        Assert.That(At(picture, 8, 56).R, Is.GreaterThan(100));
        Assert.That(At(picture, 40, 20), Is.EqualTo((0, 0, 0, 0)));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void TheHighestWinsInAnyOrder(bool highFirst)
    {
        var canvas = Canvas();
        foreach (var high in new[] { highFirst, !highFirst })
        {
            Quad(canvas, 0, 0, 64, 64, high ? 50 : 0, high ? Red : Green);
        }

        var (r, g, _, _) = At(canvas.Finish(), 32, 32);
        Assert.That(r, Is.GreaterThan(100));
        Assert.That(g, Is.LessThan(20));
    }

    [Test]
    public void ManyThreadsDrawTheSamePicture()
    {
        byte[] Draw(bool parallel)
        {
            var canvas = Canvas();
            void One(int i) => Quad(canvas, i % 40, i * 7 % 40, (i % 40) + 20, (i * 7 % 40) + 20, i, SurfacePicture.Plain((byte)i, (byte)(255 - i), 90));
            if (parallel)
            {
                Parallel.For(0, 200, One);
            }
            else
            {
                Enumerable.Range(0, 200).ToList().ForEach(One);
            }

            return canvas.Finish();
        }

        Assert.That(Draw(true), Is.EqualTo(Draw(false)));
    }

    [Test]
    public void WhatFacesDownIsNotDrawn()
    {
        var canvas = Canvas();
        Quad(canvas, 0, 0, 64, 64, 0, Green);
        Quad(canvas, 0, 0, 64, 64, 50, Red, faceDown: true);
        Assert.That(At(canvas.Finish(), 32, 32).G, Is.GreaterThan(100));
    }

    [Test]
    public void HolesShowWhatIsBelow()
    {
        // Left half solid, right half a hole.
        var fence = new SurfacePicture(2, 1, [200, 0, 0, 255, 200, 0, 0, 0], Cutoff: 0.5f);
        var canvas = Canvas();
        Quad(canvas, 0, 0, 64, 64, 0, Green);
        Quad(canvas, 0, 0, 64, 64, 1, fence);
        var picture = canvas.Finish();
        Assert.That(At(picture, 16, 32).R, Is.GreaterThan(100));
        Assert.That(At(picture, 48, 32).G, Is.GreaterThan(100));
    }

    [Test]
    public void ATintMultipliesTheColour()
    {
        var canvas = Canvas();
        Quad(canvas, 0, 0, 64, 64, 0, Gray, tint: new Vector3(1, 0, 0));
        var (r, g, b, _) = At(canvas.Finish(), 32, 32);
        Assert.That((r > 60, g, b), Is.EqualTo((true, 0, 0)));
    }

    [Test]
    public void ADecalOnlyCoversTheSurfaceItLiesOn()
    {
        var canvas = Canvas();
        Quad(canvas, 0, 0, 32, 64, 0, Green);
        Quad(canvas, 32, 0, 64, 64, 100, Green);
        Quad(canvas, 0, 0, 64, 64, 2, Red, reach: 10);
        var picture = canvas.Finish();
        Assert.That(At(picture, 8, 32).R, Is.GreaterThan(100), "on the street");
        Assert.That(At(picture, 48, 32).R, Is.LessThan(20), "not on the roof above it");
        Assert.That(At(picture, 48, 32).G, Is.GreaterThan(100));
    }

    [Test]
    public void ATowerThrowsItsShadowToTheSouthEast()
    {
        var canvas = Canvas();
        Quad(canvas, 0, 0, 64, 64, 0, Gray);
        Quad(canvas, 24, 32, 32, 40, 40, Gray);
        var picture = canvas.Finish();
        Assert.That(At(picture, 36, 27).G, Is.LessThan(At(picture, 20, 46).G * 0.8));
    }

    [TestCase(1, 1, -1, -1)]
    [TestCase(0, 0, 0, 10)]
    public void ACanvasNeedsGround(float west, float south, float east, float north) =>
        Assert.That(() => new TopDownCanvas(west, south, east, north, 8, 0, 1), Throws.ArgumentException);
}

public class MapGroundTests
{
    [Test]
    public void ABlockIsAsWideAsItIsHighAndHoldsBothSquares()
    {
        var ground = MapGround.Block(new MapSquare(-2, 1), new MapSquare(3, 2));
        var side = 6 * MapRules.SquareSize;
        Assert.That(ground.East - ground.West, Is.EqualTo(side));
        Assert.That(ground.North - ground.South, Is.EqualTo(side));
        Assert.That(ground.West, Is.EqualTo(-2 * MapRules.SquareSize));
        Assert.That(ground.South, Is.LessThanOrEqualTo(MapRules.SquareSize));
        Assert.That(ground.North, Is.GreaterThanOrEqualTo(3 * MapRules.SquareSize));
    }

    [Test]
    public void GroundGrowsToHoldBoth()
    {
        // What the minimap of Hero Testing covers, and the squares its geometry is on.
        var minimap = new MapGround(-1280, -1280, 1280, 2816);
        Assert.That(minimap.Squares, Is.EqualTo((new MapSquare(-1, -1), new MapSquare(0, 1))));
        Assert.That(MapGround.Block(new MapSquare(-2, -1), 4).With(minimap), Is.EqualTo(MapGround.Block(new MapSquare(-2, -1), 4)));
        Assert.That(MapGround.Block(new MapSquare(0, 0), 1).With(minimap).Squares, Is.EqualTo((new MapSquare(-1, -1), new MapSquare(1, 1))));
    }

    [Test]
    public void AStrayPieceFarAwayDoesNotMakeTheMapADot()
    {
        var amounts = new Dictionary<MapSquare, long> { [new(0, 0)] = 5000, [new(1, 0)] = 4000, [new(0, 1)] = 3000, [new(400, -90)] = 2 };
        Assert.That(MapGround.Around(amounts, 0.002), Is.EqualTo(MapGround.Block(new MapSquare(0, 0), 2)));
        Assert.That(() => MapGround.Around(new Dictionary<MapSquare, long>(), 0.002), Throws.ArgumentException);
    }
}
