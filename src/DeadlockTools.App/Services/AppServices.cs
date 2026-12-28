using DeadlockTools.App.Logging;
using DeadlockTools.Core;
using DeadlockTools.Core.Cache;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Settings;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>Everything the screens share, made once at start-up.</summary>
public sealed class AppServices : IDisposable
{
    private readonly DeadlockTools.Viewport.ViewportPresentation? givenPresentation;
    private volatile bool detailedLog;

    /// <param name="presentation">From the command line; null takes the setting.</param>
    public AppServices(DeadlockTools.Viewport.ViewportPresentation? presentation)
    {
        givenPresentation = presentation;
        LogsFolder = Path.Combine(Branding.DataFolder, "logs");
        LogFile = new FileLoggerProvider(LogsFolder);
        Log = new LogBuffer();
        Loggers = LoggerFactory.Create(builder =>
        {
            builder.AddProvider(LogFile);
            builder.AddProvider(Log);
            builder.SetMinimumLevel(LogLevel.Debug);
            // VRF logs every file it cannot find; the screens report what matters themselves. The filter runs for every
            // line, so Settings can turn the detailed log on and off while the app runs.
            builder.AddFilter((category, level) => detailedLog || level >= (category == "vrf" ? LogLevel.Warning : LogLevel.Information));
        });
        Logger = Loggers.CreateLogger("app");
        SettingsPath = AppSettings.DefaultPath;
        Settings = AppSettings.Load(SettingsPath, out var problem);
        SettingsProblem = problem;
        detailedLog = Settings.DetailedLog;
        Logger.LogInformation("{Product} {Version} starting ({Disclaimer}); viewport {Presentation}", Branding.ProductName, Branding.AppVersion, Branding.Disclaimer, Presentation);
        if (problem is not null)
        {
            Logger.LogWarning("{Problem}", problem);
        }

        Images = new ImageCache(ImageCache.DefaultFolder, Settings.ImageCacheBytes);
        Game = new GameService(Loggers, Images);
        PropPictures = new PropPictures(Game, Images, () => Exports!.IsWorking || GameService.IsDeadlockRunning(), Loggers);
        MapViews = new MapViews(Game, Images, Loggers);
        Blender = new BlenderService(Loggers);
        Unreal = new UnrealService(Loggers);
        Unity = new UnityService(Loggers);
        Exports = new ExportQueue(Game, Blender, Unreal, Unity, Loggers);
        Fonts = new GameFonts(Loggers.CreateLogger("fonts"));
        Updates = new UpdateService(Loggers);
    }

    /// <summary>
    /// How the viewport of the next hero reaches the screen. Off-screen by default (overlays and focus work over it);
    /// Settings or <c>--viewport native</c> use a native child window, kept for diagnosing driver problems.
    /// </summary>
    public DeadlockTools.Viewport.ViewportPresentation Presentation => givenPresentation
        ?? (Settings.NativeViewport ? DeadlockTools.Viewport.ViewportPresentation.NativeChild : DeadlockTools.Viewport.ViewportPresentation.Offscreen);

    /// <summary>
    /// Log the process's memory after a full collection each time a hero page closes: the setting, or
    /// <c>DEADLOCK_TOOLS_MEMORY_CHECK=1</c>. The collection runs off the interface thread; it is a diagnostic.
    /// </summary>
    public bool MemoryCheck => Settings.LogMemory || Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_MEMORY_CHECK") == "1";

    public string LogsFolder { get; }

    public FileLoggerProvider LogFile { get; }

    /// <summary>The newest log lines, for the Console page.</summary>
    public LogBuffer Log { get; }

    public ILoggerFactory Loggers { get; }

    public ILogger Logger { get; }

    public string SettingsPath { get; }

    public AppSettings Settings { get; private set; }

    public string? SettingsProblem { get; }

    public ImageCache Images { get; }

    public GameService Game { get; }

    public PropPictures PropPictures { get; }

    public MapViews MapViews { get; }

    /// <summary>Deadlock's own interface fonts, read from the install once it is known.</summary>
    public GameFonts Fonts { get; }

    public BlenderService Blender { get; }

    public UnrealService Unreal { get; }

    public UnityService Unity { get; }

    public ExportQueue Exports { get; }

    /// <summary>New versions of the app: check, download, restart into them.</summary>
    public UpdateService Updates { get; }

    public event EventHandler<AppSettings>? SettingsChanged;

    /// <summary>Has the pictures of the Props page drawn ahead, unless the user turned that off. Never fails: a card without one draws its own.</summary>
    public async Task PreparePicturesAsync()
    {
        if (!Settings.DrawPicturesAhead || !Game.State.IsOpen)
        {
            return;
        }

        try
        {
            await PropPictures.PrepareAsync(await Game.ListPropsAsync(CancellationToken.None));
        }
        catch (Exception e) when (e is AssetFailureException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Logger.LogWarning(e, "The pictures of props are not drawn ahead");
        }
    }

    /// <summary>Saves and applies new settings. Returns why not, or null.</summary>
    public string? UpdateSettings(Func<AppSettings, AppSettings> change)
    {
        var next = change(Settings);
        try
        {
            next.Save(SettingsPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Logger.LogError(e, "Could not save {Path}", SettingsPath);
            return $"The settings could not be saved to {SettingsPath}: {e.Message}";
        }

        Settings = next;
        detailedLog = next.DetailedLog;
        Images.MaxBytes = next.ImageCacheBytes;
        SettingsChanged?.Invoke(this, next);
        return null;
    }

    /// <summary>The text for a bug report: versions, the state of the game, Blender, Unreal Engine and Unity, the options and the latest problems.</summary>
    public string BuildReport()
    {
        var game = Game.State;
        var s = Settings;
        return DiagnosticsReport.Build(
            [
                ("Copy", Updates.IsInstalled ? "installed" : "not installed (development or unpacked)"),
                ("Game", game.IsOpen ? $"build {game.Install!.Build}" : game.Problem),
                ("Data corrections", game.Overrides?.File is { } file ? $"revision {file.Revision}, tested against build {file.LastTestedBuild}" : "none read"),
                ("Parser", DeadlockTools.Source2.ParserInfo.Description),
                ("Windows", $"{Environment.OSVersion.Version}, .NET {Environment.Version}"),
                ("Blender", Blender.State.Problem is { } problem ? $"{Blender.State.Summary}: {problem}" : Blender.State.Summary),
                ("Unreal Engine", Unreal.State.Problem is { } unrealProblem ? $"{Unreal.State.Summary}: {unrealProblem}" : Unreal.State.Summary),
                ("Unity", Unity.State.Problem is { } unityProblem ? $"{Unity.State.Summary}: {unityProblem}" : Unity.State.Summary),
                ("Preview", $"{Presentation}, {s.ViewportStyle}"),
                ("Export options", $"clips {s.ClipsOnOpen?.ToString() ?? "None"}, hidden meshes {s.IncludeHiddenMeshes}, every frame {s.KeepEveryFrame}, " +
                    $"opens in {s.ExportStartPose}, weapon and held items in the A pose {s.ShowWeaponInRestPose}, bones {s.BoneDirection}, frame rate {s.SendFrameRate}, " +
                    $"at the cursor {s.PlaceAtCursor}, fit the timeline {s.FitTimeline}"),
            ],
            [.. Log.Since(0).Where(static e => e.Level >= LogLevel.Warning).Select(static e => $"{e.LevelText} {e.TimeText} {e.Category}: {e.Message}")]);
    }

    public void Dispose()
    {
        PropPictures.Dispose();
        Exports.Dispose();
        Blender.Dispose();
        Unreal.Dispose();
        Unity.Dispose();
        Game.Dispose();
        Logger.LogInformation("Closed");
        Loggers.Dispose();
        LogFile.Dispose();
    }
}
