using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Maps;
using DeadlockTools.Source2.Maps;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.ViewModels;

/// <summary>
/// The game's maps: choose one, pick squares on its minimap if you do not need all of it, and export it with its
/// materials. Only Blender takes maps.
/// </summary>
public sealed partial class MapsViewModel : ObservableObject
{
    /// <summary>Archives above this hold more than Blender can show with materials on most PCs; the page then says so.</summary>
    private const long LargeArchive = 600L * 1024 * 1024;

    private static readonly IReadOnlySet<MapSquare> NoSquares = new HashSet<MapSquare>();

    private readonly AppServices services;
    private readonly MainViewModel main;
    private readonly ILogger logger;
    private CancellationTokenSource? overviewRequest;
    private bool loadingSettings;

    public MapsViewModel(AppServices services, MainViewModel main)
    {
        this.services = services;
        this.main = main;
        logger = services.Loggers.CreateLogger("maps");
        blenderConnected = services.Blender.State.Connected;
        services.Blender.StateChanged += (_, _) => MainViewModel.Post(UpdateBlender);
        services.SettingsChanged += (_, _) => MainViewModel.Post(LoadSettings);
        services.Exports.JobFinished += (_, _) => UpdateNote();
        LoadSettings();
    }

    public static IReadOnlyList<Choice<int>> TextureChoices { get; } =
        [.. MapRules.TextureSizes.Select(static s => new Choice<int>(s == 0 ? "The game's own size" : $"Up to {s} px", s))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMaps), nameof(ShowEmpty))]
    private IReadOnlyList<MapSummary> maps = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionText), nameof(LargeText))]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand), nameof(ExportFilesCommand))]
    private MapSummary? map;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMaps), nameof(ShowError), nameof(ShowEmpty))]
    private bool loading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMaps), nameof(ShowError), nameof(ShowEmpty))]
    private string? error;

    /// <summary>The minimap, when the game has one of this map.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverview), nameof(ShowNoOverview), nameof(SelectionText))]
    private MapOverview? overview;

    [ObservableProperty]
    private Bitmap? picture;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoOverview))]
    private bool loadingOverview;

    /// <summary>The picked squares. None means the whole map.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionText), nameof(LargeText), nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(ClearSquaresCommand))]
    private IReadOnlySet<MapSquare> squares = NoSquares;

    [ObservableProperty]
    private Choice<int>? textureSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MainActionText))]
    private bool blenderConnected;

    /// <summary>The open Blender's add-on is from before maps.</summary>
    [ObservableProperty]
    private string? addonNote;

    [ObservableProperty]
    private string exportNote = "";

    public bool ShowMaps => !Loading && Error is null && Maps.Count > 0;

    public bool ShowError => !Loading && Error is not null;

    public bool ShowEmpty => !Loading && Error is null && Maps.Count == 0;

    public bool HasOverview => Overview is not null;

    public bool ShowNoOverview => !LoadingOverview && Overview is null;

    public bool HasSelection => Squares.Count > 0;

    private bool IsLarge => Squares.Count == 0 && Map is { ArchiveBytes: > LargeArchive };

    /// <summary>Empty unless the choice is large: the note shows whenever it has text.</summary>
    public string LargeText => !IsLarge || Map is not { } m ? "" :
        $"All of {m.Name} is too much for most PCs to show with materials: Blender ran out of memory with 32 GB. It is fine in solid view. Pick the squares you need instead.";

    public string SelectionText => Map is null ? "" : Squares.Count == 0
        ? HasOverview ? "The whole map. Click or drag on the picture to pick squares." : "The whole map."
        : $"{Plural.Of(Squares.Count, "square")} of {MapRules.SquareSize * 0.0254f:0} x {MapRules.SquareSize * 0.0254f:0} m. Buildings on the edge come whole.";

    public string MainActionText => BlenderConnected ? "Send to Blender" : "Export files";

    public async Task LoadAsync()
    {
        Loading = true;
        Error = null;
        try
        {
            if (!services.Game.State.IsOpen)
            {
                Error = services.Game.State.Problem ?? "The game is not open.";
                return;
            }

            Maps = await services.Game.ListMapsAsync(CancellationToken.None);
            logger.LogInformation("{Count} maps", Maps.Count);
            Map = Maps.FirstOrDefault(m => m.Id == Map?.Id) ?? Maps.FirstOrDefault();
        }
        catch (AssetFailureException e)
        {
            Error = $"{FailureKinds.Describe(e.Kind)}: {e.Message}";
            logger.LogError(e, "Listing maps failed");
        }
        finally
        {
            Loading = false;
        }
    }

    partial void OnMapChanged(MapSummary? value)
    {
        Squares = NoSquares;
        UpdateNote();
        _ = LoadOverviewAsync(value);
    }

    private async Task LoadOverviewAsync(MapSummary? value)
    {
        overviewRequest?.Cancel();
        var mine = overviewRequest = new CancellationTokenSource();
        Overview = null;
        var old = Picture;
        Picture = null;
        old?.Dispose();
        if (value is null)
        {
            return;
        }

        LoadingOverview = true;
        try
        {
            var found = await services.Game.ReadMapOverviewAsync(value, mine.Token);
            var bitmap = found is null ? null : await Task.Run(() => new Bitmap(new MemoryStream(found.Png)), CancellationToken.None);
            if (mine.IsCancellationRequested)
            {
                bitmap?.Dispose();
                return;
            }

            Picture = bitmap;
            Overview = found;
        }
        catch (OperationCanceledException)
        {
        }
        catch (AssetFailureException e)
        {
            // The map still exports whole.
            logger.LogWarning(e, "The minimap of {Map} could not be read", value.Id);
        }
        finally
        {
            if (ReferenceEquals(overviewRequest, mine))
            {
                LoadingOverview = false;
            }
        }
    }

    private void LoadSettings()
    {
        loadingSettings = true;
        TextureSize = TextureChoices.FirstOrDefault(c => c.Value == services.Settings.MapTextureSize) ?? TextureChoices.First(static c => c.Value == MapRules.DefaultTextureSize);
        loadingSettings = false;
        UpdateNote();
        UpdateBlender();
    }

    partial void OnTextureSizeChanged(Choice<int>? value)
    {
        if (!loadingSettings && value is not null)
        {
            services.UpdateSettings(s => s with { MapTextureSize = value.Value });
        }
    }

    partial void OnSquaresChanged(IReadOnlySet<MapSquare> value) => UpdateNote();

    private void UpdateBlender()
    {
        var blender = services.Blender.State;
        var tooOld = blender.Connected && !BlenderImportOptions.KnowsMaps(blender.AddonVersion);
        BlenderConnected = blender.Connected && !tooOld;
        AddonNote = tooOld ? $"The open Blender runs add-on {blender.AddonVersion}, which cannot read maps. Install the add-on again from Plugins, then restart Blender." : null;
    }

    private void UpdateNote()
    {
        if (Map is null || services.Game.State.Install is not { } install)
        {
            ExportNote = "";
            return;
        }

        var folder = Path.Combine(services.Settings.ExportFolder, MapCatalog.PackageFolderName(Map, Squares.Count == 0 ? null : Squares, install.Build));
        ExportNote = Directory.Exists(folder) ? $"Replaces the earlier export in {folder}." : $"Writes {Path.GetFileName(folder)} in {services.Settings.ExportFolder}.";
    }

    private bool CanExport() => Map is not null;

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void Export() => Enqueue(BlenderConnected ? ExportDestination.Blender : ExportDestination.Files);

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void ExportFiles() => Enqueue(ExportDestination.Files);

    private void Enqueue(ExportDestination destination)
    {
        var settings = services.Settings;
        var chosen = Map!;
        var request = new ExportRequest(chosen.Id, [], settings.ExportFolder, Overwrite: true, Kind: AssetKind.Map, NoClips: true,
            TextureSize: settings.MapTextureSize, Squares: Squares.Count == 0 ? null : Squares);
        services.Exports.Enqueue(new ExportJob(MapCatalog.AsAsset(chosen), request, destination, settings.ImportOptions));
        main.ExportBar.Expanded = true;
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ClearSquares() => Squares = NoSquares;

    [RelayCommand]
    private void OpenPlugins() => main.ShowPage(main.Plugins);

    [RelayCommand]
    private void OpenSettings() => main.ShowSettings(SettingsSection.Installation);

    [RelayCommand]
    private Task Retry() => main.OpenGameAsync();
}
