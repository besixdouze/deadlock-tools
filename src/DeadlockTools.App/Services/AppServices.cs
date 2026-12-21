using DeadlockTools.App.Logging;
using DeadlockTools.Core;
using DeadlockTools.Core.Cache;
using DeadlockTools.Core.Settings;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>Everything the screens share, made once at start-up.</summary>
public sealed class AppServices : IDisposable
{
    public AppServices(DeadlockTools.Viewport.ViewportPresentation presentation)
    {
        Presentation = presentation;
        LogsFolder = Path.Combine(Branding.DataFolder, "logs");
        LogFile = new FileLoggerProvider(LogsFolder);
        Log = new LogBuffer();
        Loggers = LoggerFactory.Create(builder =>
        {
            builder.AddProvider(LogFile);
            builder.AddProvider(Log);
            builder.SetMinimumLevel(LogLevel.Information);
            // VRF logs every file it cannot find; the screens report what matters themselves.
            builder.AddFilter("vrf", LogLevel.Warning);
        });
        Logger = Loggers.CreateLogger("app");
        Logger.LogInformation("{Product} {Version} starting ({Disclaimer}); viewport {Presentation}", Branding.ProductName, Branding.AppVersion, Branding.Disclaimer, presentation);

        SettingsPath = AppSettings.DefaultPath;
        Settings = AppSettings.Load(SettingsPath, out var problem);
        SettingsProblem = problem;
        if (problem is not null)
        {
            Logger.LogWarning("{Problem}", problem);
        }

        Images = new ImageCache(ImageCache.DefaultFolder, Settings.ImageCacheBytes);
        Game = new GameService(Loggers, Images);
        Blender = new BlenderService(Loggers);
        Exports = new ExportQueue(Game, Blender, Loggers);
        Fonts = new GameFonts(Loggers.CreateLogger("fonts"));
        Updates = new UpdateService(Loggers);
    }

    /// <summary>
    /// How the viewport reaches the screen. Off-screen by default (overlays and focus work over it);
    /// <c>--viewport native</c> uses a native child window, kept for diagnosing driver problems.
    /// </summary>
    public DeadlockTools.Viewport.ViewportPresentation Presentation { get; }

    /// <summary>
    /// Set <c>DEADLOCK_TOOLS_MEMORY_CHECK=1</c> to log the process's memory after a full collection each time a hero
    /// page closes. The collection runs off the interface thread; it is a diagnostic, off by default.
    /// </summary>
    public bool MemoryCheck { get; } = Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_MEMORY_CHECK") == "1";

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

    /// <summary>Deadlock's own interface fonts, read from the install once it is known.</summary>
    public GameFonts Fonts { get; }

    public BlenderService Blender { get; }

    public ExportQueue Exports { get; }

    /// <summary>New versions of the app: check, download, restart into them.</summary>
    public UpdateService Updates { get; }

    public event EventHandler<AppSettings>? SettingsChanged;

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
        Images.MaxBytes = next.ImageCacheBytes;
        SettingsChanged?.Invoke(this, next);
        return null;
    }

    public void Dispose()
    {
        Exports.Dispose();
        Blender.Dispose();
        Game.Dispose();
        Logger.LogInformation("Closed");
        Loggers.Dispose();
        LogFile.Dispose();
    }
}
