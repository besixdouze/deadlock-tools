using System.Text.Json;
using System.Text.Json.Serialization;
using DeadlockTools.Core.Audio;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Cache;
using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Viewport;

namespace DeadlockTools.Core.Settings;

/// <summary>The app's settings, in <c>settings.json</c> in the data folder. Every value has a working default.</summary>
public sealed record AppSettings
{
    public const string FileName = "settings.json";

    public static string DefaultPath => Path.Combine(Branding.DataFolder, FileName);

    public static string DefaultExportFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Branding.ProductName, "Exports");

    /// <summary>The Deadlock folder the user confirmed; null means detect it through Steam.</summary>
    public string? GameFolder { get; init; }

    public string ExportFolder { get; init; } = DefaultExportFolder;

    /// <summary>blender.exe for installing the add-on; null means the newest one in Program Files.</summary>
    public string? BlenderPath { get; init; }

    /// <summary>The .uproject the Unreal plugin is installed into; null until the user chooses one.</summary>
    public string? UnrealProject { get; init; }

    /// <summary>The Unity project folder the package is installed into; null until the user chooses one.</summary>
    public string? UnityProject { get; init; }

    public long ImageCacheBytes { get; init; } = ImageCache.DefaultMaxBytes;

    /// <summary>Draw the pictures of the Props page before they are asked for, while the app has nothing else to do.</summary>
    public bool DrawPicturesAhead { get; init; } = true;

    /// <summary>Show heroes the game has not released on the Characters screen.</summary>
    public bool ShowUnreleased { get; init; }

    /// <summary>The clips ticked for export when a hero opens; null ticks none.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ClipPreset>))]
    public ClipPreset? ClipsOnOpen { get; init; } = ClipPreset.Essentials;

    /// <summary>Write every animation frame instead of leaving out the ones that follow from their neighbours.</summary>
    public bool KeepEveryFrame { get; init; }

    /// <summary>What Blender shows right after an import.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<StartPose>))]
    public StartPose ExportStartPose { get; init; } = StartPose.Rest;

    /// <summary>How Blender draws the bones.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<BoneDirection>))]
    public BoneDirection BoneDirection { get; init; } = BoneDirection.Game;

    /// <summary>Blender puts the hero at its 3D cursor instead of the scene's origin.</summary>
    public bool PlaceAtCursor { get; init; }

    /// <summary>Blender sets the scene's frame range to a clip when it plays.</summary>
    public bool FitTimeline { get; init; } = true;

    /// <summary>What Blender does when the scene's frame rate differs from the clips'.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<FrameRateChoice>))]
    public FrameRateChoice SendFrameRate { get; init; } = FrameRateChoice.Ask;

    /// <summary>The settings Blender needs with every package.</summary>
    [JsonIgnore]
    public BlenderImportOptions ImportOptions => new(SendFrameRate, BoneDirection, PlaceAtCursor, FitTimeline);

    /// <summary>Export meshes the default body group hides.</summary>
    public bool IncludeHiddenMeshes { get; init; }

    /// <summary>The longest side of a map's pictures in pixels; 0 keeps the game's own size.</summary>
    public int MapTextureSize { get; init; } = Maps.MapRules.DefaultTextureSize;

    /// <summary>How loud the Audio page plays, from 0 to 1.</summary>
    public double SoundVolume { get; init; } = 0.7;

    /// <summary>What the Audio page writes: the game's MP3, or WAV.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<SoundFormat>))]
    public SoundFormat SoundFormat { get; init; } = SoundFormat.Original;

    /// <summary>Keep the weapon and the other held items visible in the rest (A) pose, where the game leaves many at the feet.</summary>
    public bool ShowWeaponInRestPose { get; init; }

    /// <summary>How the hero screen's viewport looks.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ViewportStyle>))]
    public ViewportStyle ViewportStyle { get; init; } = ViewportStyle.Minimal;

    /// <summary>Clips start over at their end in the preview.</summary>
    public bool LoopClips { get; init; } = true;

    /// <summary>Draw the preview in a child window of its own: for telling a driver problem from an app problem.</summary>
    public bool NativeViewport { get; init; }

    /// <summary>Write debug lines to the log and the Console as well.</summary>
    public bool DetailedLog { get; init; }

    /// <summary>Log how much memory the app holds after each hero closes.</summary>
    public bool LogMemory { get; init; }

    /// <summary>Look for a new version of the app once at start (installed copies only).</summary>
    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Whether the first-run steps were finished or skipped.</summary>
    public bool FirstRunDone { get; init; }

    /// <summary>How many opened heroes Home remembers.</summary>
    public const int RecentHeroLimit = 6;

    /// <summary>Hero ids the user opened, the latest first.</summary>
    public IReadOnlyList<string> RecentHeroes { get; init; } = [];

    /// <summary>These settings with a hero moved to the front of <see cref="RecentHeroes"/>.</summary>
    public AppSettings WithRecentHero(string heroId) => this with
    {
        RecentHeroes = [heroId, .. RecentHeroes.Where(id => !string.Equals(id, heroId, StringComparison.Ordinal)).Take(RecentHeroLimit - 1)],
    };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Reads the settings; a missing file gives defaults, an unreadable one gives defaults and a note.</summary>
    public static AppSettings Load(string path, out string? problem)
    {
        problem = null;
        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            problem = $"{path} could not be read ({e.Message}); the defaults are used until the settings are saved again.";
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, path, overwrite: true);
    }
}
