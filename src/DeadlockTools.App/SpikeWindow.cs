using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DeadlockTools.App.Viewport;
using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Viewport;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Vpk;
using DeadlockTools.Viewport;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeadlockTools.App;

/// <summary>
/// Milestone 3 spike: Haze in the viewport, hosted either as a native child window or off-screen, with a toolbar,
/// a timeline, a text box to test focus and a label drawn over the viewport to test what covers what.
/// Run with <c>--viewport native</c> or <c>--viewport offscreen</c>.
/// </summary>
public sealed class SpikeWindow : Window
{
    private readonly HeroViewport? viewport;
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
    private readonly TextBlock frameText = new() { VerticalAlignment = VerticalAlignment.Center, Width = 140 };
    private readonly Slider timeline = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button playButton = new() { Content = "Pause" };
    private readonly TextBlock stallText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
    private ViewportOptions options = ViewportOptions.Default;
    private bool updatingTimeline;
    private double worstStallMs;
    private long fpsSince = Stopwatch.GetTimestamp();
    private long fpsFrames;
    private double fps;
    private long lastTick = Stopwatch.GetTimestamp();

    public SpikeWindow(string[] args)
    {
        var mode = args.SkipWhile(a => a != "--viewport").Skip(1).FirstOrDefault() ?? "offscreen";
        var presentation = mode == "native" ? ViewportPresentation.NativeChild : ViewportPresentation.Offscreen;
        Title = $"Deadlock Tools viewport spike ({presentation})";
        Width = 1280;
        Height = 800;
        Background = new SolidColorBrush(Color.Parse("#12110F"));

        var install = new SteamGameLocator().Detect();
        Control centre;
        if (install is null)
        {
            centre = new TextBlock { Text = "Deadlock was not found.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        else
        {
            var logs = new Logging.FileLoggerProvider(Path.Combine(Core.Branding.DataFolder, "logs"));
            viewport = new HeroViewport(install, presentation, logs.CreateLogger("viewport"));
            viewport.PlaybackChanged += (_, state) => Dispatcher.UIThread.Post(() => ShowPlayback(state));
            viewport.Failed += (_, e) =>
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "deadlock-tools-spike-error.txt"), e.ToString());
                Dispatcher.UIThread.Post(() => status.Text = "Viewport failed: " + e.Message);
            };
            if (presentation == ViewportPresentation.Offscreen)
            {
                centre = new OffscreenViewportControl(viewport);
                viewport.Start();
            }
            else
            {
                centre = new NativeViewportHost(viewport);
            }

            _ = LoadAsync(install);
        }

        var overlay = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#CC221F1C")),
            Padding = new Thickness(10, 6),
            Margin = new Thickness(12),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = "Avalonia label over the viewport" },
        };

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8) };
        toolbar.Children.Add(Toggle("Grid", true, v => options = options with { Grid = v }));
        toolbar.Children.Add(Toggle("Wireframe", false, v => options = options with { Wireframe = v }));
        toolbar.Children.Add(Toggle("Skeleton", false, v => options = options with { Skeleton = v }));
        toolbar.Children.Add(Toggle("Textures", true, v => options = options with { Textures = v }));
        toolbar.Children.Add(Toggle("Weapon", true, v => options = options with { Weapon = v }));
        var reset = new Button { Content = "Reset view" };
        reset.Click += (_, _) => viewport?.ResetCamera();
        toolbar.Children.Add(reset);
        toolbar.Children.Add(new TextBox { Width = 200, PlaceholderText = "Type here to test focus" });
        toolbar.Children.Add(status);

        playButton.Click += (_, _) => viewport?.SetPlaying(viewport.Playback is not { Playing: true });
        timeline.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !updatingTimeline)
            {
                viewport?.SeekFrame((int)Math.Round(timeline.Value));
            }
        };
        var bottom = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(playButton, Dock.Left);
        DockPanel.SetDock(frameText, Dock.Right);
        DockPanel.SetDock(stallText, Dock.Right);
        bottom.Children.Add(playButton);
        bottom.Children.Add(stallText);
        bottom.Children.Add(frameText);
        bottom.Children.Add(timeline);

        var middle = new Grid();
        middle.Children.Add(centre);
        middle.Children.Add(overlay);

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(bottom);
        root.Children.Add(middle);
        Content = root;

        // Measures how late the interface thread runs a 16 ms timer: the worst delay is a freeze.
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) =>
        {
            var now = Stopwatch.GetTimestamp();
            var ms = Stopwatch.GetElapsedTime(lastTick, now).TotalMilliseconds - 16;
            lastTick = now;
            worstStallMs = Math.Max(worstStallMs, ms);
            if (Stopwatch.GetElapsedTime(fpsSince, now).TotalSeconds >= 1 && viewport is not null)
            {
                fps = (viewport.FramesDrawn - fpsFrames) / Stopwatch.GetElapsedTime(fpsSince, now).TotalSeconds;
                fpsFrames = viewport.FramesDrawn;
                fpsSince = now;
            }

            stallText.Text = $"{fps:0} fps, UI worst delay since load {worstStallMs:0} ms";
        });
        timer.Start();
        Closed += (_, _) => viewport?.Dispose();
    }

    private ToggleButton Toggle(string text, bool on, Action<bool> apply)
    {
        var button = new ToggleButton { Content = text, IsChecked = on };
        button.IsCheckedChanged += (_, _) =>
        {
            apply(button.IsChecked == true);
            viewport?.SetOptions(options);
        };
        return button;
    }

    private async Task LoadAsync(Core.Game.GameInstall install)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            status.Text = "Reading Haze…";
            var (detail, clip) = await Task.Run(() =>
            {
                using var session = GameSession.Open(install);
                var catalog = new HeroCatalog(session);
                var hero = catalog.Load("hero_haze");
                return (hero, StartClip.Choose(hero.Clips, null));
            });
            await viewport!.Ready;
            status.Text = "Loading the model…";
            await viewport.LoadAsync(detail, CancellationToken.None);
            if (clip is not null)
            {
                await viewport.PlayAsync(clip.Path, CancellationToken.None);
            }

            status.Text = $"Haze, {clip?.Name ?? "bind pose"}, ready in {watch.Elapsed.TotalSeconds:0.0} s";
            worstStallMs = 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "deadlock-tools-spike-error.txt"), e.ToString());
            status.Text = "Failed: " + e.Message;
        }
    }

    private void ShowPlayback(PlaybackState state)
    {
        updatingTimeline = true;
        timeline.Maximum = Math.Max(1, state.FrameCount - 1);
        timeline.Value = state.Frame;
        updatingTimeline = false;
        frameText.Text = $"Frame {state.Frame + 1} / {state.FrameCount}";
        playButton.Content = state.Playing ? "Pause" : "Play";
    }
}
