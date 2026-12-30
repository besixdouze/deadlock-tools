using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core;
using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Props;
using DeadlockTools.Core.Viewport;
using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2;
using DeadlockTools.Viewport;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.ViewModels;

/// <summary>
/// One hero or prop: clips on the left, the game's renderer in the middle, facts and export on the right. The viewport
/// belongs to this page and is disposed with it, which frees its OpenGL context and everything it decoded.
/// </summary>
public sealed partial class HeroViewModel : ObservableObject, IDisposable
{
    public static readonly float[] Speeds = [0.25f, 0.5f, 1f, 1.5f, 2f];

    private readonly AppServices services;
    private readonly MainViewModel main;
    private readonly ILogger logger;
    private readonly CancellationTokenSource closing = new();

    /// <summary>Held while the 3D preview is open: it needs the graphics card more than pictures for later.</summary>
    private IDisposable? drawingAhead;
    private List<ClipRowViewModel> rows = [];
    private bool applyingPlayback;
    private bool startingClip;
    private ClipRowViewModel? beforeRestPose;

    public HeroViewModel(AppServices services, HeroSummary hero, MainViewModel main)
    {
        this.services = services;
        this.main = main;
        Hero = hero;
        logger = services.Loggers.CreateLogger("hero");
        includeHidden = services.Settings.IncludeHiddenMeshes;
        weaponInRestPose = services.Settings.ShowWeaponInRestPose;
        studioViewport = services.Settings.ViewportStyle == ViewportStyle.Studio;
        loop = services.Settings.LoopClips;
        services.Blender.StateChanged += OnBlenderChanged;
        services.Unreal.StateChanged += OnUnrealChanged;
        services.Unity.StateChanged += OnUnityChanged;
        services.SettingsChanged += OnSettingsChanged;
    }

    public HeroSummary Hero { get; }

    public string Name => Hero.Name;

    /// <summary>False for a prop: no weapon, no movement presets, and it may have no skeleton and no clips.</summary>
    public bool IsHero => Hero.Kind == AssetKind.Hero;

    /// <summary>False for a weapon or held item out of a hero's model: its parts are known, so there are no hidden ones to choose.</summary>
    public bool IsWholeModel => PropRules.CutOutOf(Hero.Id) is null;

    /// <summary>The list this page goes back to.</summary>
    public string ListName => IsHero ? "Characters" : "Props";

    public string BackText => $"Back to {ListName}";

    public string Subtitle => Hero.Note ?? (Hero.IsReleased || !IsHero ? Hero.Id : $"{Hero.Id}, not released");

    /// <summary>The hero's background art from the game, behind the page. Null until read, or when it has none.</summary>
    [ObservableProperty]
    private Bitmap? backgroundArt;

    /// <summary>The game's hand-lettered name as geometry. Null when missing: the name shows in the block font.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTextName))]
    private Geometry? nameGeometry;

    public bool ShowTextName => NameGeometry is null;

    /// <summary>Set once the hero's facts are read; the view creates the viewport control from it.</summary>
    [ObservableProperty]
    private HeroViewport? viewport;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail), nameof(ShowClips), nameof(HasSkeleton))]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand), nameof(ExportFilesCommand), nameof(SendToUnrealCommand), nameof(SendToUnityCommand))]
    private HeroDetail? detail;

    public bool HasDetail => Detail is not null;

    /// <summary>A crate has no clips, and then no clip list or timeline either. Heroes always do.</summary>
    public bool ShowClips => IsHero || Detail is { Clips.Count: > 0 };

    public bool HasSkeleton => IsHero || Detail is { BoneCount: > 0 };

    [ObservableProperty]
    private bool loading = true;

    [ObservableProperty]
    private string loadingText = "Reading the game files";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? error;

    [ObservableProperty]
    private string? errorReport;

    public bool HasError => Error is not null;

    [ObservableProperty]
    private string? viewportStatus;

    // ---- Clips

    /// <summary>Group headers and clip rows, filtered by the search.</summary>
    public ObservableCollection<object> ClipItems { get; } = [];

    [ObservableProperty]
    private string clipSearch = "";

    [ObservableProperty]
    private ClipRowViewModel? previewed;

    [ObservableProperty]
    private string selectionText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand), nameof(ExportFilesCommand), nameof(SendToUnrealCommand), nameof(SendToUnityCommand))]
    private int selectedCount;

    [ObservableProperty]
    private string clipCountText = "";

    [ObservableProperty]
    private bool noClipMatches;

    partial void OnClipSearchChanged(string value) => FillClipItems();

    partial void OnPreviewedChanged(ClipRowViewModel? value)
    {
        if (value is { Clip.Loaded: true })
        {
            _ = PlayAsync(value);
        }
    }

    /// <summary>
    /// The hero without a clip, as the artists bound it to its bones. Playing a clip turns it off; turning it off plays the
    /// clip that was on before.
    /// </summary>
    [ObservableProperty]
    private bool inRestPose;

    partial void OnInRestPoseChanged(bool value)
    {
        ApplyOptions();
        if (value)
        {
            // No clip is the current one now, so a click on any clip plays it, the last one too.
            beforeRestPose = Previewed;
            Previewed = null;
            _ = ShowRestPoseAsync();
        }
        else if (!startingClip)
        {
            Previewed = beforeRestPose;
        }
    }

    // ---- Viewport and timeline

    [ObservableProperty]
    private bool showGrid = ViewportOptions.Default.Grid;

    [ObservableProperty]
    private bool wireframe = ViewportOptions.Default.Wireframe;

    [ObservableProperty]
    private bool showSkeleton = ViewportOptions.Default.Skeleton;

    [ObservableProperty]
    private bool showTextures = ViewportOptions.Default.Textures;

    [ObservableProperty]
    private bool showWeapon = ViewportOptions.Default.Weapon;

    /// <summary>
    /// Studio: a framed viewport with the renderer's background and the floor grid. Off (the default, minimal): the
    /// hero alone over the page and its art, with the controls in small floating bars.
    /// </summary>
    [ObservableProperty]
    private bool studioViewport;

    [ObservableProperty]
    private bool playing;

    [ObservableProperty]
    private bool loop;

    [ObservableProperty]
    private float speed = 1f;

    [ObservableProperty]
    private double frame;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastFrame), nameof(SliderEnd), nameof(CanScrub), nameof(HasClip))]
    private int frameCount;

    [ObservableProperty]
    private string frameText = "No clip";

    [ObservableProperty]
    private string rateText = "";

    public int LastFrame => Math.Max(0, FrameCount - 1);

    /// <summary>The slider's end. A slider from 0 to 0 would stand at its end, as if the clip were over.</summary>
    public int SliderEnd => Math.Max(1, LastFrame);

    public bool CanScrub => LastFrame > 0;

    public bool HasClip => FrameCount > 0;

    public IReadOnlyList<float> SpeedChoices => Speeds;

    partial void OnShowGridChanged(bool value) => ApplyOptions();

    partial void OnWireframeChanged(bool value) => ApplyOptions();

    partial void OnShowSkeletonChanged(bool value) => ApplyOptions();

    partial void OnShowTexturesChanged(bool value) => ApplyOptions();

    partial void OnShowWeaponChanged(bool value) => ApplyOptions();

    partial void OnStudioViewportChanged(bool value)
    {
        services.UpdateSettings(s => s with { ViewportStyle = value ? ViewportStyle.Studio : ViewportStyle.Minimal });
        ApplyOptions();
    }

    partial void OnPlayingChanged(bool value)
    {
        if (!applyingPlayback)
        {
            Viewport?.SetPlaying(value);
        }
    }

    /// <summary>The user's choice, kept for the next clip and the next hero. The viewport never changes it.</summary>
    partial void OnLoopChanged(bool value)
    {
        Viewport?.SetLoop(value);
        services.UpdateSettings(s => s with { LoopClips = value });
    }

    partial void OnSpeedChanged(float value)
    {
        if (!applyingPlayback)
        {
            Viewport?.SetSpeed(value);
        }
    }

    partial void OnFrameChanged(double value)
    {
        if (!applyingPlayback && Viewport is not null)
        {
            // Dragging the timeline holds the pose where the user leaves it.
            Playing = false;
            Viewport.SeekFrame((int)Math.Round(value));
        }
    }

    // ---- Facts

    public ObservableCollection<FactViewModel> Files { get; } = [];

    public ObservableCollection<string> Warnings { get; } = [];

    [ObservableProperty]
    private string weaponTitle = "";

    [ObservableProperty]
    private string weaponConfidenceText = "";

    [ObservableProperty]
    private Tone weaponTone;

    [ObservableProperty]
    private string weaponExplanation = "";

    [ObservableProperty]
    private string skeletonText = "";

    [ObservableProperty]
    private string modelText = "";

    [ObservableProperty]
    private string materialsText = "";

    public bool HasWarnings => Warnings.Count > 0;

    // ---- Export

    [ObservableProperty]
    private bool includeHidden;

    /// <summary>Keep the weapon and the other held items in the A pose. Off by default: the game leaves many at the feet there.</summary>
    [ObservableProperty]
    private bool weaponInRestPose;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MainActionText), nameof(MainDestination), nameof(MainSends), nameof(MainIsBlender), nameof(MainIsUnreal), nameof(MainIsUnity), nameof(UnrealIsSecond), nameof(UnityIsSecond))]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    private bool blenderConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MainActionText), nameof(MainDestination), nameof(MainSends), nameof(MainIsBlender), nameof(MainIsUnreal), nameof(MainIsUnity), nameof(UnrealIsSecond), nameof(UnityIsSecond))]
    private bool unrealConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MainActionText), nameof(MainDestination), nameof(MainSends), nameof(MainIsBlender), nameof(MainIsUnreal), nameof(MainIsUnity), nameof(UnrealIsSecond), nameof(UnityIsSecond))]
    private bool unityConnected;

    [ObservableProperty]
    private string exportNote = "";

    /// <summary>Where the main button sends: the first that listens of Blender, Unreal Engine and Unity, else nowhere.</summary>
    public ExportDestination MainDestination => BlenderConnected ? ExportDestination.Blender
        : UnrealConnected ? ExportDestination.Unreal
        : UnityConnected ? ExportDestination.Unity
        : ExportDestination.Files;

    public string MainActionText => MainDestination switch
    {
        ExportDestination.Blender => "Send to Blender",
        ExportDestination.Unreal => "Send to Unreal Engine",
        ExportDestination.Unity => "Send to Unity",
        _ => "Export files",
    };

    public bool MainSends => MainDestination != ExportDestination.Files;

    /// <summary>The main button carries the mark of the program it sends to.</summary>
    public bool MainIsBlender => MainDestination == ExportDestination.Blender;

    public bool MainIsUnreal => MainDestination == ExportDestination.Unreal;

    public bool MainIsUnity => MainDestination == ExportDestination.Unity;

    /// <summary>Another program has the main button, and this one is open too: it gets a button of its own.</summary>
    public bool UnrealIsSecond => UnrealConnected && !MainIsUnreal;

    public bool UnityIsSecond => UnityConnected && !MainIsUnity;

    public string ExportFolder => services.Settings.ExportFolder;

    partial void OnIncludeHiddenChanged(bool value) => services.UpdateSettings(s => s with { IncludeHiddenMeshes = value });

    partial void OnWeaponInRestPoseChanged(bool value)
    {
        services.UpdateSettings(s => s with { ShowWeaponInRestPose = value });
        ApplyOptions();
    }

    public async Task LoadAsync()
    {
        var ct = closing.Token;
        BlenderConnected = services.Blender.State.Connected;
        UnrealConnected = services.Unreal.State.Connected;
        UnityConnected = services.Unity.State.Connected;
        await LoadNameAsync(ct);
        try
        {
            LoadingText = $"Reading {Hero.Name}";
            var detail = await (IsHero ? services.Game.LoadHeroAsync(Hero.Id, ct) : services.Game.LoadPropAsync(Hero.Id, ct));
            if (ct.IsCancellationRequested)
            {
                return;
            }

            Detail = detail;
            FillFacts(detail);
            rows = [.. detail.Clips.Select(c => new ClipRowViewModel(c, this))];
            // A thing cut out of a hero comes with all of the hero's clips, and few who want the gun want those.
            var cutOut = detail.OnlyParts is not null;
            if (services.Settings.ClipsOnOpen is { } preset && !cutOut)
            {
                // The other presets look for how heroes name their movement.
                ApplyPreset(IsHero ? preset : ClipPreset.Everything);
            }
            else
            {
                SelectNone();
            }

            FillClipItems();

            LoadingText = "Starting the renderer";
            var install = services.Game.State.Install!;
            drawingAhead = services.PropPictures.Hold();
            var view = new HeroViewport(install, services.Presentation, services.Loggers.CreateLogger("viewport"));
            view.PlaybackChanged += OnPlayback;
            view.Failed += (_, e) => MainViewModel.Post(() => ShowViewportError(e));
            if (view.Presentation == ViewportPresentation.Offscreen)
            {
                view.Start();
            }

            // A native viewport starts once the view has made its child window.
            Viewport = view;
            // The background is the largest image the page reads (decoded once per game build, then cached): after
            // the hero, so it never delays the model.
            _ = LoadBackgroundAsync(ct);
            await view.Ready.WaitAsync(ct);

            LoadingText = $"Loading {Hero.Name}'s model";
            await view.LoadAsync(detail, ct);
            ApplyOptions();
            Loading = false;

            // Open on a clip that plays, never the bind pose. Without its hero a gun is better seen lying still.
            if (cutOut)
            {
                return;
            }

            var start = StartClip.Choose(detail.Clips, services.Game.DefaultClipOverride(Hero.Id));
            Previewed = start is null ? null : rows.FirstOrDefault(r => r.Clip == start);
            if (start is null && ShowClips)
            {
                ViewportStatus = "None of its clips load, so the bind pose shows.";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            logger.LogError(e, "Opening {Hero} failed", Hero.Id);
            Loading = false;
            Error = e is AssetFailureException failure ? $"{FailureKinds.Describe(failure.Kind)}: {e.Message} {FailureKinds.Remedy(failure.Kind)}" : e.Message;
            ErrorReport = Core.Diagnostics.ErrorReport.Build(e, services.Game.State.Install?.Build, ParserInfo.Description, $"open {Hero.Id}");
        }
    }

    private void ShowViewportError(Exception e)
    {
        logger.LogError(e, "Viewport of {Hero} failed", Hero.Id);
        Loading = false;
        Error = $"The 3D preview stopped: {e.Message}";
        ErrorReport = Core.Diagnostics.ErrorReport.Build(e, services.Game.State.Install?.Build, ParserInfo.Description, $"viewport {Hero.Id}");
    }

    private async Task ShowRestPoseAsync()
    {
        if (Viewport is null)
        {
            return;
        }

        foreach (var r in rows)
        {
            r.IsPlaying = false;
        }

        ViewportStatus = null;
        try
        {
            await Viewport.ShowRestPoseAsync(closing.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The A pose of {Hero} could not be shown", Hero.Id);
            ViewportStatus = $"The A pose could not be shown: {e.Message}";
        }
    }

    private async Task PlayAsync(ClipRowViewModel row)
    {
        if (Viewport is null)
        {
            return;
        }

        startingClip = true;
        InRestPose = false;
        startingClip = false;

        foreach (var r in rows)
        {
            r.IsPlaying = r == row;
        }

        ViewportStatus = $"Decoding {row.Name}";
        try
        {
            // Before the clip starts, so a short one cannot begin a second round first.
            Viewport.SetLoop(Loop);
            await Viewport.PlayAsync(row.Clip.Path, closing.Token);
            ViewportStatus = null;
            Viewport.SetSpeed(Speed);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Clip {Clip} of {Hero} could not play", row.Clip.Path, Hero.Id);
            ViewportStatus = $"{row.Name} could not play: {e.Message}";
            row.Problem = e.Message;
        }
    }

    private void OnPlayback(object? sender, PlaybackState state) => MainViewModel.Post(() =>
    {
        applyingPlayback = true;
        try
        {
            FrameCount = state.FrameCount;
            Frame = state.Frame;
            Playing = state.Playing;
            FrameText = state.FrameCount > 0 ? $"{state.Frame + 1} / {state.FrameCount}" : InRestPose ? "A pose" : "No clip";
            RateText = state.FrameCount > 0 ? $"{state.Fps:0.##} fps" : "";
        }
        finally
        {
            applyingPlayback = false;
        }
    });

    /// <summary>The A pose follows the export's own rule for the weapon and held items, so the preview shows what Blender gets.</summary>
    private void ApplyOptions() => Viewport?.SetOptions(new ViewportOptions(ShowGrid, Wireframe, ShowSkeleton, ShowTextures,
        Weapon: InRestPose ? WeaponInRestPose : ShowWeapon, HeldItems: !InRestPose || WeaponInRestPose, Transparent: !StudioViewport));

    [RelayCommand]
    private void ResetView() => Viewport?.ResetCamera();

    [RelayCommand]
    private void TogglePlay()
    {
        if (InRestPose)
        {
            InRestPose = false;
        }
        else
        {
            Playing = !Playing;
        }
    }

    [RelayCommand]
    private void StepFrame(int delta)
    {
        if (FrameCount > 0)
        {
            Frame = Math.Clamp((int)Frame + delta, 0, LastFrame);
        }
    }

    // ---- Clip list

    private void FillClipItems()
    {
        var words = ClipSearch.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var shown = rows.Where(r => words.All(w => r.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || r.Clip.Group.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();

        ClipItems.Clear();
        foreach (var group in ClipGrouper.GroupsInDisplayOrder)
        {
            var inGroup = shown.Where(r => r.Clip.Group == group).OrderBy(static r => r.Name, StringComparer.Ordinal).ToList();
            if (inGroup.Count == 0)
            {
                continue;
            }

            ClipItems.Add(new ClipGroupViewModel(group, inGroup.Count, rows.Count(r => r.Clip.Group == group)));
            foreach (var row in inGroup)
            {
                ClipItems.Add(row);
            }
        }

        NoClipMatches = shown.Count == 0;
        ClipCountText = words.Length == 0 ? $"{rows.Count} clips" : $"{shown.Count} of {rows.Count} clips";
    }

    [RelayCommand]
    private void ApplyPreset(ClipPreset preset)
    {
        if (Detail is null)
        {
            return;
        }

        var chosen = ClipPresets.Select(preset, Detail.Clips, services.Game.DefaultClipOverride(Hero.Id)).ToHashSet();
        foreach (var row in rows)
        {
            row.SetSelected(chosen.Contains(row.Clip) && row.Clip.Loaded);
        }

        SelectionChanged();
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var row in rows)
        {
            row.SetSelected(false);
        }

        SelectionChanged();
    }

    [RelayCommand]
    private void ClearClipSearch() => ClipSearch = "";

    internal void SelectionChanged()
    {
        SelectedCount = rows.Count(static r => r.IsSelected);
        SelectionText = SelectedCount == 0 ? IsHero ? "No clips selected" : ShowClips ? "No clips selected: the model alone" : "The model with its materials and textures" : $"{SelectedCount} clip{(SelectedCount == 1 ? "" : "s")} selected";
        UpdateExportNote();
    }

    // ---- Facts

    private void FillFacts(HeroDetail detail)
    {
        var weapon = detail.Weapon;
        (WeaponTone, WeaponConfidenceText) = weapon.Confidence switch
        {
            WeaponConfidence.High => (Tone.Good, "High confidence"),
            WeaponConfidence.Medium => (Tone.Warning, "Medium confidence"),
            WeaponConfidence.Override => (Tone.Good, "Set by overrides"),
            _ => (Tone.Warning, "Not found"),
        };
        WeaponTitle = weapon.Parts.Count == 0
            ? "No weapon mesh"
            : string.Join(", ", weapon.Parts.Select(static p => p.Material is null ? p.Mesh : $"{p.Mesh} ({Path.GetFileNameWithoutExtension(p.Material)})"));
        WeaponExplanation = weapon.Bones.Count == 0 ? weapon.Explanation : $"{weapon.Explanation} Bones: {string.Join(", ", weapon.Bones)}.";

        // Cloth-heavy heroes have hundreds of loose root bones; name the first few.
        const int namedRoots = 3;
        var roots = string.Join(", ", detail.RootBones.Take(namedRoots));
        SkeletonText = detail.BoneCount == 0 ? "None: the game gives this model no bones."
            : detail.RootBones.Count <= namedRoots
            ? $"{detail.BoneCount} bones; root{(detail.RootBones.Count == 1 ? "" : "s")} {roots}"
            : $"{detail.BoneCount} bones; {detail.RootBones.Count} roots: {roots} and {detail.RootBones.Count - namedRoots} more";
        var shownMeshes = detail.Meshes.Count(static m => m.VisibleByDefault);
        ModelText = $"{Plural.Of(detail.Meshes.Count, "mesh", "meshes")} ({shownMeshes} shown by default)";
        MaterialsText = $"{Plural.Of(detail.Materials.Count, "material")}: {string.Join(", ", detail.Materials.Select(static m => Path.GetFileNameWithoutExtension(m.Path)))}";

        Files.Clear();
        if (detail.Hero.ModelPath is { } model)
        {
            Files.Add(new FactViewModel("Model", model));
        }

        foreach (var graph in detail.AnimationGraphs)
        {
            Files.Add(new FactViewModel("Animation graph", graph));
        }

        foreach (var related in detail.RelatedModels)
        {
            Files.Add(new FactViewModel("Related model", related));
        }

        Warnings.Clear();
        foreach (var warning in detail.Warnings)
        {
            Warnings.Add(warning);
        }

        OnPropertyChanged(nameof(HasWarnings));
    }

    /// <summary>Everything a bug report needs about this hero, for "Copy report".</summary>
    public string BuildReport()
    {
        var text = new StringBuilder();
        text.AppendLine($"{Branding.ProductName} {Branding.AppVersion} ({Branding.Disclaimer})");
        text.AppendLine($"Parser: {ParserInfo.Description}");
        text.AppendLine($"Game build: {services.Game.State.Install?.Build}");
        text.AppendLine($"{Hero.Kind}: {Hero.Name} ({Hero.Id}), model {Hero.ModelPath}");
        if (Detail is { } detail)
        {
            text.AppendLine($"Clips: {detail.Clips.Count} ({detail.Clips.Count(static c => !c.Loaded)} not loaded); weapon {detail.Weapon.Confidence}: {WeaponTitle}");
            foreach (var warning in detail.Warnings)
            {
                text.AppendLine($"Warning: {warning}");
            }
        }

        if (ErrorReport is not null)
        {
            text.AppendLine().AppendLine(ErrorReport);
        }

        return text.ToString();
    }

    /// <summary>What this hero says, on the Audio page.</summary>
    [RelayCommand]
    private void ShowAudio() => main.ShowAudio(Hero.Id);

    [RelayCommand]
    private Task CopyReport() => ClipboardService.SetTextAsync(BuildReport());

    [RelayCommand]
    private static Task Copy(string text) => ClipboardService.SetTextAsync(text);

    // ---- Export

    private bool CanExport() => Detail is not null && (SelectedCount > 0 || !IsHero);

    /// <summary>The main action: send when the add-on or the plugin is listening, else export files.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private void Export() => Enqueue(MainDestination);

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void ExportFiles() => Enqueue(ExportDestination.Files);

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void SendToUnreal() => Enqueue(ExportDestination.Unreal);

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void SendToUnity() => Enqueue(ExportDestination.Unity);

    private void Enqueue(ExportDestination destination)
    {
        var clips = rows.Where(static r => r.IsSelected).Select(static r => r.Clip.Path).ToList();
        var settings = services.Settings;
        var request = new ExportRequest(Hero.Id, clips, settings.ExportFolder, IncludeHidden && IsWholeModel, settings.KeepEveryFrame, Overwrite: true,
            settings.ExportStartPose, WeaponInRestPose ? RestPoseWeapon.Shown : RestPoseWeapon.Hidden, Hero.Kind, NoClips: clips.Count == 0);
        var job = new ExportJob(Hero, request, destination, settings.ImportOptions);
        services.Exports.Enqueue(job);
        main.ExportBar.Expanded = true;
    }

    private void UpdateExportNote()
    {
        var build = services.Game.State.Install?.Build ?? 0;
        var existing = Path.Combine(services.Settings.ExportFolder, Source2.Export.GltfPackageExporter.PackageFolderName(Hero.Name, build));
        ExportNote = Directory.Exists(existing)
            ? $"Replaces the earlier export in {existing}."
            : $"Writes {Path.GetFileName(existing)} in {services.Settings.ExportFolder}.";
    }

    private void OnBlenderChanged(object? sender, BlenderState state) => MainViewModel.Post(() => BlenderConnected = state.Connected);

    private void OnUnrealChanged(object? sender, EditorState state) => MainViewModel.Post(() => UnrealConnected = state.Connected);

    private void OnUnityChanged(object? sender, EditorState state) => MainViewModel.Post(() => UnityConnected = state.Connected);

    private void OnSettingsChanged(object? sender, Core.Settings.AppSettings settings) => MainViewModel.Post(() =>
    {
        OnPropertyChanged(nameof(ExportFolder));
        UpdateExportNote();
    });

    /// <summary>The hand-lettered name, drawn from the game's own vector file. Small and quick: read before the hero.</summary>
    private async Task LoadNameAsync(CancellationToken ct)
    {
        try
        {
            if (await services.Game.ReadNameGraphicAsync(Hero, ct) is { } graphic && !ct.IsCancellationRequested)
            {
                var group = new GeometryGroup { FillRule = FillRule.NonZero };
                foreach (var data in graphic.Paths)
                {
                    group.Children.Add(StreamGeometry.Parse(data));
                }

                NameGeometry = group;
            }
        }
        catch (Exception e) when (e is AssetFailureException or FormatException or InvalidOperationException)
        {
            logger.LogWarning("{Hero}: hand-lettered name not drawn, the name shows in the block font instead: {Reason}", Hero.Id, e.Message);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task LoadBackgroundAsync(CancellationToken ct)
    {
        try
        {
            if (await services.Game.ReadBackgroundAsync(Hero, ct) is not { } png || ct.IsCancellationRequested)
            {
                return;
            }

            var bitmap = await Task.Run(() => new Bitmap(new MemoryStream(png)), ct);
            if (ct.IsCancellationRequested)
            {
                bitmap.Dispose();
                return;
            }

            BackgroundArt = bitmap;
        }
        catch (Exception e) when (e is AssetFailureException or IOException or InvalidOperationException or ArgumentException)
        {
            logger.LogWarning("{Hero}: background art not shown: {Reason}", Hero.Id, e.Message);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        closing.Cancel();
        // Drop the hero's data once the page has faded out: views and automation clients can outlive the page.
        DispatcherTimer.RunOnce(() =>
        {
            Previewed = null;
            ClipItems.Clear();
            rows = [];
            Files.Clear();
            Warnings.Clear();
            Detail = null;
            NameGeometry = null;
            var art = BackgroundArt;
            BackgroundArt = null;
            art?.Dispose();
        }, Theme.Motion.Slow * 2, DispatcherPriority.Background);
        services.Blender.StateChanged -= OnBlenderChanged;
        services.Unreal.StateChanged -= OnUnrealChanged;
        services.Unity.StateChanged -= OnUnityChanged;
        services.SettingsChanged -= OnSettingsChanged;
        if (Viewport is { } view)
        {
            view.PlaybackChanged -= OnPlayback;
            Viewport = null;
            // Disposing joins the render thread; do it off the interface thread.
            var heroId = Hero.Id;
            var check = services.MemoryCheck;
            _ = Task.Run(() =>
            {
                view.Dispose();
                if (check)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    using var process = System.Diagnostics.Process.GetCurrentProcess();
                    logger.LogInformation("Memory after closing {Hero}: managed {Managed} MB, private {Private} MB, working set {WorkingSet} MB",
                        heroId, GC.GetTotalMemory(false) >> 20, process.PrivateMemorySize64 >> 20, process.WorkingSet64 >> 20);
                }
            });
        }

        drawingAhead?.Dispose();
        closing.Dispose();
    }
}

/// <summary>A group heading in the clip list.</summary>
public sealed record ClipGroupViewModel(string Name, int Shown, int Total)
{
    public string CountText => Shown == Total ? $"{Total}" : $"{Shown} of {Total}";
}

/// <summary>One clip: its facts, whether it is in the export, and whether it is playing.</summary>
public sealed partial class ClipRowViewModel(ClipInfo clip, HeroViewModel owner) : ObservableObject
{
    public ClipInfo Clip => clip;

    public string Name => clip.Name;

    public string LengthText => !clip.Loaded ? "" : clip.Frames <= 1 ? "pose" : $"{clip.Duration:0.00} s";

    public string RateText => !clip.Loaded ? "" : clip.Frames <= 1 ? "1 frame" : $"{clip.Fps:0.##} fps · {clip.Frames} f";

    public bool IsOffset => clip.Additive;

    /// <summary>There is nothing to tick: the clip is unreadable or not in the game.</summary>
    public bool IsMissing => !clip.Loaded;

    /// <summary>The game's animation graph names the clip, but Valve has not put its file in the game. Not a fault.</summary>
    public bool IsNotShipped => !clip.Shipped;

    public bool IsUnreadable => !clip.Loaded && clip.Shipped;

    public string ToolTipText => clip.Loaded ? $"{clip.Path}{(clip.Additive ? "\nOffset clip: it adds to another pose, so alone it can look odd." : "")}"
        : clip.Shipped ? $"{clip.Path}\nThe file is in the game but could not be read, so it cannot be previewed or exported. The warnings say why."
        : $"{clip.Path}\nThe game's animation graph names this clip, but Valve has not put the file in the game yet. There is nothing to preview or export.";

    [ObservableProperty]
    private bool isSelected;

    [ObservableProperty]
    private bool isPlaying;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    private string? problem;

    public bool HasProblem => Problem is not null;

    private bool quiet;

    partial void OnIsSelectedChanged(bool value)
    {
        if (!quiet)
        {
            owner.SelectionChanged();
        }
    }

    /// <summary>Sets the checkbox without recounting; the caller recounts once.</summary>
    internal void SetSelected(bool value)
    {
        quiet = true;
        IsSelected = value;
        quiet = false;
    }
}

/// <summary>A labelled value with a copy button.</summary>
public sealed record FactViewModel(string Label, string Value);
