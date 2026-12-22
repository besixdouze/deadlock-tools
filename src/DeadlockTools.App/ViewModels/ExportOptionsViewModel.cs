using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Settings;

namespace DeadlockTools.App.ViewModels;

/// <summary>
/// The Export options page: what every export writes and how Blender takes it. Each option changes a real export; the
/// two that a hero page also shows are the same settings. Also holds the export folder, which Settings shows too.
/// </summary>
public sealed partial class ExportOptionsViewModel : ObservableObject
{
    private readonly AppServices services;
    private bool loading;

    public ExportOptionsViewModel(AppServices services)
    {
        this.services = services;
        // The hero page saves some of these as well.
        services.SettingsChanged += (_, _) => MainViewModel.Post(Load);
        services.Blender.StateChanged += (_, _) => MainViewModel.Post(UpdateAddonNote);
        Load();
    }

    public static IReadOnlyList<Choice<ClipPreset?>> ClipChoices { get; } =
    [
        new(ClipPresets.Label(ClipPreset.Essentials), ClipPreset.Essentials),
        new(ClipPresets.Label(ClipPreset.AllMovement), ClipPreset.AllMovement),
        new(ClipPresets.Label(ClipPreset.Everything), ClipPreset.Everything),
        new("None", null),
    ];

    public static IReadOnlyList<Choice<StartPose>> StartPoseChoices { get; } =
    [
        new("The A pose", StartPose.Rest),
        new("The idle clip, ready to play", StartPose.Clip),
    ];

    public static IReadOnlyList<Choice<BoneDirection>> BoneChoices { get; } =
    [
        new("As in the game", BoneDirection.Game),
        new("Balanced", BoneDirection.Balanced),
        new("Connected", BoneDirection.Connected),
    ];

    public static IReadOnlyList<Choice<FrameRateChoice>> FrameRateChoices { get; } =
    [
        new("Ask in Blender each time", FrameRateChoice.Ask),
        new("Keep the scene's frame rate", FrameRateChoice.Keep),
        new("Switch to the clips' rate", FrameRateChoice.Switch),
    ];

    [ObservableProperty]
    private string exportFolder = "";

    [ObservableProperty]
    private Choice<ClipPreset?>? clips;

    [ObservableProperty]
    private bool includeHidden;

    [ObservableProperty]
    private bool keepEveryFrame;

    [ObservableProperty]
    private Choice<StartPose>? opensIn;

    [ObservableProperty]
    private bool weaponInRestPose;

    [ObservableProperty]
    private Choice<BoneDirection>? bones;

    [ObservableProperty]
    private Choice<FrameRateChoice>? frameRate;

    [ObservableProperty]
    private bool placeAtCursor;

    [ObservableProperty]
    private bool fitTimeline;

    /// <summary>Why the settings could not be saved.</summary>
    [ObservableProperty]
    private string? message;

    /// <summary>Set while the open Blender's add-on is too old for a chosen option.</summary>
    [ObservableProperty]
    private string? addonNote;

    private void Load()
    {
        loading = true;
        var s = services.Settings;
        ExportFolder = s.ExportFolder;
        Clips = ClipChoices.First(c => c.Value == s.ClipsOnOpen);
        IncludeHidden = s.IncludeHiddenMeshes;
        KeepEveryFrame = s.KeepEveryFrame;
        OpensIn = StartPoseChoices.First(c => c.Value == s.ExportStartPose);
        WeaponInRestPose = s.ShowWeaponInRestPose;
        Bones = BoneChoices.First(c => c.Value == s.BoneDirection);
        FrameRate = FrameRateChoices.First(c => c.Value == s.SendFrameRate);
        PlaceAtCursor = s.PlaceAtCursor;
        FitTimeline = s.FitTimeline;
        loading = false;
        UpdateAddonNote();
    }

    private void UpdateAddonNote()
    {
        var blender = services.Blender.State;
        AddonNote = blender.Connected && services.Settings.ImportOptions.NeedsNewerAddon(blender.AddonVersion)
            ? $"The open Blender runs add-on {blender.AddonVersion}, which leaves out the bone direction, the 3D cursor and the timeline options. " +
              "Install the add-on again from Plugins, then restart Blender."
            : null;
    }

    partial void OnClipsChanged(Choice<ClipPreset?>? value) => Save(value, static (s, v) => s with { ClipsOnOpen = v.Value });

    partial void OnIncludeHiddenChanged(bool value) => Save(s => s with { IncludeHiddenMeshes = value });

    partial void OnKeepEveryFrameChanged(bool value) => Save(s => s with { KeepEveryFrame = value });

    partial void OnOpensInChanged(Choice<StartPose>? value) => Save(value, static (s, v) => s with { ExportStartPose = v.Value });

    partial void OnWeaponInRestPoseChanged(bool value) => Save(s => s with { ShowWeaponInRestPose = value });

    partial void OnBonesChanged(Choice<BoneDirection>? value) => Save(value, static (s, v) => s with { BoneDirection = v.Value });

    partial void OnFrameRateChanged(Choice<FrameRateChoice>? value) => Save(value, static (s, v) => s with { SendFrameRate = v.Value });

    partial void OnPlaceAtCursorChanged(bool value) => Save(s => s with { PlaceAtCursor = value });

    partial void OnFitTimelineChanged(bool value) => Save(s => s with { FitTimeline = value });

    private void Save<T>(Choice<T>? choice, Func<AppSettings, Choice<T>, AppSettings> change)
    {
        if (choice is not null)
        {
            Save(s => change(s, choice));
        }
    }

    private void Save(Func<AppSettings, AppSettings> change)
    {
        if (!loading)
        {
            Message = services.UpdateSettings(change);
        }
    }

    [RelayCommand]
    private async Task ChooseExportFolder()
    {
        if (await DialogService.PickFolderAsync("Choose where exports go", ExportFolder) is { } folder)
        {
            Save(s => s with { ExportFolder = folder });
        }
    }

    [RelayCommand]
    private void OpenExportFolder()
    {
        Directory.CreateDirectory(ExportFolder);
        Shell.OpenFolder(ExportFolder);
    }

    /// <summary>The options as they are in a new install. The export folder stays.</summary>
    [RelayCommand]
    private void ResetOptions()
    {
        var d = new AppSettings();
        Save(s => s with
        {
            ClipsOnOpen = d.ClipsOnOpen,
            IncludeHiddenMeshes = d.IncludeHiddenMeshes,
            KeepEveryFrame = d.KeepEveryFrame,
            ExportStartPose = d.ExportStartPose,
            ShowWeaponInRestPose = d.ShowWeaponInRestPose,
            BoneDirection = d.BoneDirection,
            SendFrameRate = d.SendFrameRate,
            PlaceAtCursor = d.PlaceAtCursor,
            FitTimeline = d.FitTimeline,
        });
    }
}
