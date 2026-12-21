using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Viewport;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Heroes;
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
