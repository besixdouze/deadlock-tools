using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Props;
using DeadlockTools.Core.Viewport;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Props;
using DeadlockTools.Source2.Vpk;
using DeadlockTools.Viewport;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>
/// Renders Haze off-screen, as the app does, with no window on screen. The minimal hero screen relies on transparent
/// frames: empty pixels must keep zero alpha through post-processing so the page's art shows behind the hero.
/// </summary>
[Category("RequiresGame")]
[NonParallelizable]
public class ViewportRenderTests
{
    private const int Width = 240;
    private const int Height = 360;

    private GameInstall? install;

    [OneTimeSetUp]
    public void FindGame()
    {
        var folder = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_GAME_DIR");
        if (string.IsNullOrEmpty(folder))
        {
            Assert.Ignore("Set DEADLOCK_TOOLS_GAME_DIR to the Deadlock folder to run game tests.");
        }

        var found = new SteamGameLocator().Validate(folder);
        Assert.That(found.IsSuccess, Is.True, found.Error);
        install = found.Value;
        HeroViewport.InitializeOnMainThread();
    }

    [Test]
    public async Task TransparentFramesLeaveEverythingButTheHeroClear()
    {
        using var session = GameSession.Open(install!);
        var detail = new HeroCatalog(session).Load("hero_haze");
        var idle = StartClip.Choose(detail.Clips, null) ?? throw new AssertionException("Haze has no start clip.");

        using var viewport = new HeroViewport(install!, ViewportPresentation.Offscreen, NullLogger.Instance);
        byte[]? latest = null;
        var lockObject = new Lock();
        viewport.FrameReady += (_, frame) =>
        {
            if (frame.Width == Width && frame.Height == Height)
            {
                lock (lockObject)
                {
                    latest = (byte[])frame.Pixels.Clone();
                }
            }

            frame.Release();
        };

        viewport.Start();
        await viewport.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        viewport.Resize(Width, Height);
        await viewport.LoadAsync(detail, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));
        // A playing clip draws every frame, so the latest frame always has the options set before it.
        await viewport.PlayAsync(idle.Path, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        async Task<byte[]> FrameWith(ViewportOptions options)
        {
            viewport.SetOptions(options);
            await Task.Delay(1500);
            lock (lockObject)
            {
                return latest ?? throw new AssertionException("No frame arrived.");
            }
        }

        var clear = Stats(await FrameWith(ViewportOptions.Default with { Grid = false, Transparent = true }));
        var studio = Stats(await FrameWith(ViewportOptions.Default));
        TestContext.Out.WriteLine($"transparent: {clear}");
        TestContext.Out.WriteLine($"studio: {studio}");

        Assert.Multiple(() =>
        {
            Assert.That(clear.CornerAlpha, Is.All.EqualTo(0), "the corners are empty: nothing drawn there");
            Assert.That(clear.ClearShare, Is.GreaterThan(0.4), "most of the frame around the hero is clear");
            Assert.That(clear.SolidShare, Is.GreaterThan(0.03), "the hero itself is solid");
            Assert.That(studio.CornerAlpha, Is.All.EqualTo(255), "the studio background fills the frame");
            Assert.That(studio.ClearShare, Is.Zero);
        });
    }

    /// <summary>The A pose button: a clip moves the hero, the rest pose brings back exactly what the model showed before any clip.</summary>
    [Test]
    public async Task TheRestPoseComesBackAfterAClip()
    {
        using var session = GameSession.Open(install!);
        var detail = new HeroCatalog(session).Load("hero_haze");
        var idle = StartClip.Choose(detail.Clips, null) ?? throw new AssertionException("Haze has no start clip.");

        using var viewport = new HeroViewport(install!, ViewportPresentation.Offscreen, NullLogger.Instance);
        byte[]? latest = null;
        viewport.FrameReady += (_, frame) =>
        {
            if (frame.Width == Width && frame.Height == Height)
            {
                Volatile.Write(ref latest, (byte[])frame.Pixels.Clone());
            }

            frame.Release();
        };

        viewport.Start();
        await viewport.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        viewport.Resize(Width, Height);
        await viewport.LoadAsync(detail, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));
        viewport.SetOptions(ViewportOptions.Default with { Grid = false, Transparent = true });

        async Task<HashSet<int>> Shape()
        {
            await Task.Delay(1200);
            var pixels = Volatile.Read(ref latest) ?? throw new AssertionException("No frame arrived.");
            return [.. Enumerable.Range(0, Width * Height).Where(p => pixels[p * 4 + 3] > 128)];
        }

        static double Overlap(HashSet<int> a, HashSet<int> b) => a.Intersect(b).Count() / (double)a.Union(b).Count();

        var before = await Shape();
        await viewport.PlayAsync(idle.Path, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        var moving = await Shape();
        Assert.That(viewport.Playback.FrameCount, Is.GreaterThan(1));
        await viewport.ShowRestPoseAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        var after = await Shape();
        TestContext.Out.WriteLine($"overlap with the first picture: clip {Overlap(before, moving):0.00}, rest pose {Overlap(before, after):0.00}");

        Assert.Multiple(() =>
        {
            Assert.That(viewport.Playback.ClipPath, Is.Null);
            Assert.That(viewport.Playback.FrameCount, Is.Zero);
            Assert.That(viewport.Playback.Playing, Is.False);
            Assert.That(Overlap(before, moving), Is.LessThan(0.8), "the clip is another pose");
            Assert.That(Overlap(before, after), Is.GreaterThan(0.98), "the rest pose is the one the model came with");
        });
    }

    /// <summary>
    /// The game draws a simpler model when a hero is small on screen. The weapon is known by the parts of the full one, so in a small
    /// window the renderer's own choice brought Paige's books back.
    /// </summary>
    [Test]
    public Task TheWeaponStaysHiddenInASmallWindow() =>
        HidingTakesPixelsAway("hero_bookworm", static hide => ViewportOptions.Default with { Weapon = !hide }, atLeast: 0.05);

    /// <summary>Abrams's book is a mesh of its own, Harrow's bag two materials of the body.</summary>
    [TestCase("hero_atlas")]
    [TestCase("hero_nurse")]
    public Task HeldItemsHideAndComeBack(string heroId) =>
        HidingTakesPixelsAway(heroId, static hide => ViewportOptions.Default with { HeldItems = !hide }, atLeast: 0.005);

    private async Task HidingTakesPixelsAway(string heroId, Func<bool, ViewportOptions> options, double atLeast)
    {
        using var session = GameSession.Open(install!);
        var detail = new HeroCatalog(session).Load(heroId);

        using var viewport = new HeroViewport(install!, ViewportPresentation.Offscreen, NullLogger.Instance);
        byte[]? latest = null;
        viewport.FrameReady += (_, frame) =>
        {
            if (frame.Width == Width / 2 && frame.Height == Height / 2)
            {
                Volatile.Write(ref latest, (byte[])frame.Pixels.Clone());
            }

            frame.Release();
        };

        viewport.Start();
        await viewport.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        viewport.Resize(Width / 2, Height / 2);
        await viewport.LoadAsync(detail, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));

        async Task<int> Covered(bool hide)
        {
            viewport.SetOptions(options(hide) with { Grid = false, Transparent = true });
            await Task.Delay(800);
            var pixels = Volatile.Read(ref latest) ?? throw new AssertionException("No frame arrived.");
            return Enumerable.Range(0, Width * Height / 4).Count(p => pixels[p * 4 + 3] > 128);
        }

        int[] covered = [await Covered(false), await Covered(true), await Covered(false), await Covered(true)];
        TestContext.Out.WriteLine($"{heroId}: pixels with, without, with, without: {string.Join(", ", covered)}");

        Assert.Multiple(() =>
        {
            Assert.That(covered[1], Is.LessThan(covered[0] * (1 - atLeast)));
            Assert.That(covered[2], Is.EqualTo(covered[0]).Within(covered[0] * atLeast / 5));
            Assert.That(covered[3], Is.EqualTo(covered[1]).Within(covered[0] * atLeast / 5));
        });
    }

    /// <summary>The Props page's pictures: one renderer draws model after model, each alone on a clear background.</summary>
    [Test]
    public async Task OneRendererTakesPicturesOfManyProps()
    {
        using var session = GameSession.Open(install!);
        var catalog = new PropCatalog(session);
        var props = catalog.List();
        // Some of every kind; DEADLOCK_TOOLS_PICTURES names a folder to keep them in, to look at.
        var chosen = props.GroupBy(static p => p.Kind).SelectMany(static g => g.Take(g.Key <= PropKind.TroopersAndBosses ? 26 : 1)).ToList();
        var keep = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_PICTURES");

        using var viewport = new HeroViewport(install!, ViewportPresentation.Offscreen, NullLogger.Instance);
        viewport.Start();
        await viewport.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var seen = new HashSet<string>();
        var empty = new List<string>();
        foreach (var prop in chosen)
        {
            var started = timer.ElapsedMilliseconds;
            var idle = prop.Kind is PropKind.Scenery or PropKind.Buildings ? null : StartClip.Choose(catalog.Load(prop).Clips, null);
            var read = timer.ElapsedMilliseconds;
            var picture = await viewport.TakePictureAsync(prop.ModelPath, idle?.Path, 320, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
            // An empty 320 x 320 WebP takes a few dozen bytes.
            if (picture is not { Length: >= 1000 })
            {
                empty.Add($"{prop.Id} ({idle?.Name ?? "no clip"}, {picture?.Length ?? 0} bytes)");
                continue;
            }

            TestContext.Out.WriteLine($"{prop.Kind} {prop.Name}: {read - started} + {timer.ElapsedMilliseconds - read} ms, {picture.Length / 1024} KB, {idle?.Name}");
            if (keep is not null)
            {
                File.WriteAllBytes(Path.Combine(keep, $"{(int)prop.Kind}-{prop.Name.Replace('/', ' ')}.webp"), picture);
            }

            seen.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(picture)));
        }

        using var process = System.Diagnostics.Process.GetCurrentProcess();
        TestContext.Out.WriteLine($"{chosen.Count} pictures in {timer.Elapsed.TotalSeconds:0.0} s, {process.PrivateMemorySize64 >> 20} MB private");
        Assert.That(empty, Is.Empty, "something is drawn");
        // Two list entries may look the same, but the renderer must not keep showing the model before.
        Assert.That(seen, Has.Count.GreaterThan(chosen.Count * 9 / 10));
    }

    /// <summary>A gun and an umbrella out of one model: each alone, and never the hero.</summary>
    [Test]
    public async Task AThingCutOutOfAHeroIsDrawnAlone()
    {
        using var session = GameSession.Open(install!);
        var catalog = new PropCatalog(session);
        var keep = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_PICTURES");
        // DEADLOCK_TOOLS_PICTURES names a folder to keep the pictures of every hero's things in, to look at.
        var chosen = keep is null
            ? [catalog.Find("heroes_wip/vampirebat/vampirebat#weapon"), catalog.Find("heroes_wip/vampirebat/vampirebat#umbrella")]
            : new HeroCatalog(session).List().Where(static h => h.IsReleased).SelectMany(h => HeroThings.Of(new HeroCatalog(session).Load(h.Id)).Select(t => PropRules.Carried(h.Id, h.Name, h.ModelPath!, t, null))).ToList();

        using var viewport = new HeroViewport(install!, ViewportPresentation.Offscreen, NullLogger.Instance);
        viewport.Start();
        await viewport.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        var hero = await viewport.TakePictureAsync(chosen[0].ModelPath, null, 320, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        var seen = new HashSet<string> { Convert.ToHexString(hero!) };
        foreach (var thing in chosen)
        {
            var picture = await viewport.TakePictureAsync(thing.ModelPath, null, 320, CancellationToken.None, thing.CutOut!.Parts).WaitAsync(TimeSpan.FromSeconds(30));
            // Null when nothing shows. Sinclair's wand is thin: 800 bytes.
            Assert.That(picture, Is.Not.Null, $"{thing.Name} is drawn");
            Assert.That(picture, Has.Length.GreaterThan(400), $"{thing.Name} is drawn");
            Assert.That(seen.Add(Convert.ToHexString(picture!)), Is.True, $"{thing.Name} looks like nothing before it");
            if (keep is not null)
            {
                File.WriteAllBytes(Path.Combine(keep, $"{thing.Name}.webp"), picture!);
            }
        }
    }

    /// <summary>
    /// The loop button, as the hero page uses it: off lets the clip finish and hold, Play starts it over, and on again
    /// keeps it going. The renderer reads its loop flag only when a clip starts, so each step is on a playing clip.
    /// </summary>
    [Test]
    public async Task ALoopTurnedOffStopsAtTheEndOfTheClip()
    {
        using var session = GameSession.Open(install!);
        var detail = new HeroCatalog(session).Load("hero_haze");
        var idle = StartClip.Choose(detail.Clips, null) ?? throw new AssertionException("Haze has no start clip.");
        var length = TimeSpan.FromSeconds((idle.Frames - 1) / idle.Fps);

        using var viewport = new HeroViewport(install!, ViewportPresentation.Offscreen, NullLogger.Instance);
        viewport.FrameReady += (_, frame) => frame.Release();
        viewport.Start();
        await viewport.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        viewport.Resize(Width, Height);
        await viewport.LoadAsync(detail, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));
        viewport.SetSpeed(2);
        await viewport.PlayAsync(idle.Path, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        async Task<PlaybackState> Until(Func<PlaybackState, bool> reached, string what)
        {
            for (var waited = TimeSpan.Zero; waited < length + TimeSpan.FromSeconds(10); waited += TimeSpan.FromMilliseconds(20))
            {
                if (reached(viewport.Playback))
                {
                    return viewport.Playback;
                }

                await Task.Delay(20);
            }

            throw new AssertionException($"{what} did not happen: {viewport.Playback}");
        }

        async Task<bool> WrapsAround()
        {
            var last = viewport.Playback.Frame;
            for (var waited = TimeSpan.Zero; waited < length + TimeSpan.FromSeconds(3); waited += TimeSpan.FromMilliseconds(20))
            {
                await Task.Delay(20);
                var now = viewport.Playback.Frame;
                if (now < last)
                {
                    return true;
                }

                last = now;
            }

            return false;
        }

        // Past the first round, where the clip's time is longer than the clip.
        Assert.That(await WrapsAround(), Is.True, "clips loop to begin with");
        await Until(static p => p.Frame > 3, "the second round");
        viewport.SetLoop(false);
        await Task.Delay(100);
        Assert.That(viewport.Playback.Playing && viewport.Playback.Frame < idle.Frames - 1, Is.True, $"the round goes on: {viewport.Playback}");
        var stopped = await Until(static p => !p.Playing, "stopping at the end");
        Assert.That((stopped.Frame, stopped.Loop), Is.EqualTo((stopped.FrameCount - 1, false)), "it holds the last frame");
        var drawn = viewport.FramesDrawn;
        await Task.Delay(500);
        Assert.That(viewport.FramesDrawn - drawn, Is.LessThanOrEqualTo(2), "a held frame is not drawn again and again");

        viewport.SetPlaying(true);
        await Until(p => p.Playing && p.Frame > 0 && p.Frame < p.FrameCount / 2, "playing again from the start");
        await Until(static p => !p.Playing, "stopping a second time");

        viewport.SetLoop(true);
        await Until(static p => p.Playing, "the loop going on");
        Assert.That(await WrapsAround(), Is.True, "loops again");
        viewport.SetPlaying(false);
        viewport.SetLoop(false);
        await Task.Delay(200);
        viewport.SetLoop(true);
        await Task.Delay(200);
        Assert.That(viewport.Playback.Playing, Is.False, "the loop button never starts a clip the user paused");
    }

    private sealed record FrameStats(int[] CornerAlpha, double ClearShare, double SolidShare)
    {
        public override string ToString() => $"corners {string.Join(",", CornerAlpha)}, clear {ClearShare:P1}, solid {SolidShare:P1}";
    }

    private static FrameStats Stats(byte[] bgra)
    {
        int Alpha(int x, int y) => bgra[((y * Width) + x) * 4 + 3];
        var clear = 0;
        var solid = 0;
        for (var i = 3; i < bgra.Length; i += 4)
        {
            clear += bgra[i] == 0 ? 1 : 0;
            solid += bgra[i] == 255 ? 1 : 0;
        }

        var total = (double)(Width * Height);
        return new FrameStats([Alpha(0, 0), Alpha(Width - 1, 0), Alpha(0, Height - 1), Alpha(Width - 1, Height - 1)], clear / total, solid / total);
    }
}
