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
/// The game's maps: choose one, pick squares on its picture if you do not need all of it, and export it with its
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
    private bool visible;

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

    /// <summary>The map in colour from above; until that is drawn, the game's minimap if this map has one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverview), nameof(ShowOverviewNote), nameof(SelectionText))]
    private MapOverview? overview;

    [ObservableProperty]
    private Bitmap? picture;

    [ObservableProperty]
    private bool loadingOverview;

    /// <summary>How far drawing the picture is, or why there is none. Null when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOverviewNote))]
    private string? overviewNote;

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

    public bool ShowOverviewNote => HasOverview && !string.IsNullOrEmpty(OverviewNote);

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

    /// <summary>The page came on screen. Pictures that have to be drawn wait for this: drawing one keeps the processor busy for a while.</summary>
    public void Shown()
    {
        visible = true;
        if (Map is { } chosen && !LoadingOverview && Overview is not { InColor: true } && OverviewNote is null)
        {
            _ = LoadOverviewAsync(chosen);
        }
    }

    public void Hidden() => visible = false;

    private async Task LoadOverviewAsync(MapSummary? value)
    {
        overviewRequest?.Cancel();
        var mine = overviewRequest = new CancellationTokenSource();
        var ct = mine.Token;
        Show(null, null);
        OverviewNote = null;
        if (value is null)
        {
            LoadingOverview = false;
            return;
        }

        LoadingOverview = true;
        try
        {
            if (await services.MapViews.TryReadAsync(value, ct) is { } kept)
            {
                await ShowAsync(kept, ct);
                return;
            }

            if (await ReadMinimapAsync(value, ct) is { } minimap)
            {
                await ShowAsync(minimap, ct);
            }

            if (!visible)
            {
                return;
            }

            // Both take most of the processor and gigabytes of memory.
            while (services.Exports.IsWorking)
            {
                OverviewNote = "The map is drawn from above once the export is done";
                await Task.Delay(500, ct);
            }

            // The minimap is there to pick squares on in the meantime; they stay picked.
            OverviewNote = "Drawing the map from above";
            var progress = new Progress<JobProgress>(p =>
            {
                if (!ct.IsCancellationRequested && LoadingOverview)
                {
                    OverviewNote = $"Drawing the map from above{(p is { Current: { } done, Total: { } all } ? $": {done * 100 / all} %" : "")}";
                }
            });
            using (services.PropPictures.Hold())
            {
                await ShowAsync(await services.MapViews.DrawAsync(value, progress, ct), ct);
            }

            LoadingOverview = false;
            OverviewNote = null;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is AssetFailureException or IOException or InvalidDataException or OutOfMemoryException or AggregateException)
        {
            // The map still exports, whole or by the squares of its minimap.
            logger.LogWarning(e, "{Map} could not be drawn from above", value.Id);
            LoadingOverview = false;
            OverviewNote = $"The map could not be drawn from above: {e.Message}";
        }
        finally
        {
            if (ReferenceEquals(overviewRequest, mine))
            {
                LoadingOverview = false;
            }
        }
    }

    private async Task<MapOverview?> ReadMinimapAsync(MapSummary value, CancellationToken ct)
    {
        try
        {
            return await services.Game.ReadMapOverviewAsync(value, ct);
        }
        catch (AssetFailureException e)
        {
            logger.LogWarning(e, "The minimap of {Map} could not be read", value.Id);
            return null;
        }
    }

    private async Task ShowAsync(MapOverview found, CancellationToken ct)
    {
        var bitmap = await Task.Run(() => new Bitmap(new MemoryStream(found.Picture)), CancellationToken.None);
        if (ct.IsCancellationRequested)
        {
            bitmap.Dispose();
            throw new OperationCanceledException(ct);
        }

        Show(found, bitmap);
    }

    private void Show(MapOverview? found, Bitmap? bitmap)
    {
        var old = Picture;
        Picture = bitmap;
        Overview = found;
        old?.Dispose();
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
