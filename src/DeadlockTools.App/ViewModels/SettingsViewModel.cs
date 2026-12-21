using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core;
using DeadlockTools.Core.Blender;
using DeadlockTools.Source2;

namespace DeadlockTools.App.ViewModels;

/// <summary>A labelled choice for a combo box.</summary>
public sealed record Choice<T>(string Label, T Value)
{
    public override string ToString() => Label;
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppServices services;
    private readonly MainViewModel main;

    public UpdatesViewModel Updates => main.Updates;

    public SettingsViewModel(AppServices services, MainViewModel main)
    {
        this.services = services;
        this.main = main;
        Blender = new BlenderPanelViewModel(services);
        services.Game.StateChanged += (_, _) => MainViewModel.Post(Load);
        Load();
    }

    public BlenderPanelViewModel Blender { get; }

    public static IReadOnlyList<Choice<FrameRateChoice>> FrameRateChoices { get; } =
    [
        new("Ask in Blender each time", FrameRateChoice.Ask),
        new("Keep the scene's frame rate", FrameRateChoice.Keep),
        new("Switch the scene to the clips' rate", FrameRateChoice.Switch),
    ];

    public static IReadOnlyList<Choice<long>> CacheChoices { get; } =
    [
        new("64 MB", 64L << 20),
        new("128 MB", 128L << 20),
        new("256 MB", 256L << 20),
        new("512 MB", 512L << 20),
        new("1 GB", 1024L << 20),
    ];

    [ObservableProperty]
    private string gameFolder = "";

    [ObservableProperty]
    private string gameStatus = "";

    [ObservableProperty]
    private string exportFolder = "";

    [ObservableProperty]
    private string blenderExe = "";

    [ObservableProperty]
    private Choice<FrameRateChoice>? frameRate;

    [ObservableProperty]
    private Choice<long>? cacheLimit;

    [ObservableProperty]
    private string cacheText = "";

    [ObservableProperty]
    private string? message;

    [ObservableProperty]
    private bool busy;

    public ObservableCollection<string> About { get; } = [];

    public string SourceUrl => Branding.RepositoryUrl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LicenseButtonText))]
    private bool showLicense;

    public string LicenseButtonText => ShowLicense ? "Hide the licence" : "Licence (MIT)";

    /// <summary>The app's licence, from the LICENSE.txt that ships beside it.</summary>
    public string LicenseText { get; } = ReadLicense();

    private static string ReadLicense()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "LICENSE.txt");
        if (!File.Exists(file))
        {
            return $"{file} is missing. The app is under the MIT licence.";
        }

        // The file wraps at 80 columns; joined, the text fills the panel.
        return PlainText.JoinWrappedLines(File.ReadAllText(file));
    }

    private bool loading;

    private void Load()
    {
        loading = true;
        var settings = services.Settings;
        var state = services.Game.State;
        GameFolder = settings.GameFolder ?? state.Install?.InstallFolder ?? "";
        GameStatus = state.IsOpen
            ? $"Build {state.Install!.Build}{(settings.GameFolder is null ? ", found through Steam" : ", chosen by you")}"
            : state.Problem ?? "";
        ExportFolder = settings.ExportFolder;
        BlenderExe = settings.BlenderPath ?? Blender.BlenderPath ?? "";
        FrameRate = FrameRateChoices.First(c => c.Value == settings.SendFrameRate);
        CacheLimit = CacheChoices.FirstOrDefault(c => c.Value == settings.ImageCacheBytes) ?? CacheChoices[2];
        UpdateCacheText();

        About.Clear();
        About.Add($"{Branding.ProductName} {Branding.AppVersion}. {Branding.Disclaimer} Deadlock and its assets belong to Valve Corporation.");
        About.Add("Free and open source: the app is under the MIT licence, and the Blender add-on is a separate program " +
                  "under GPL-3.0-or-later. No ads, accounts or paid features.");
        About.Add($"Reads game files with {ParserInfo.Description}.");
        if (state.Overrides is { } overrides)
        {
            About.Add(overrides.File is { } file
                ? $"Data corrections: revision {file.Revision}, tested against build {file.LastTestedBuild} ({overrides.Source})."
                : $"Data corrections: none could be read ({overrides.Source}).");
        }

        About.Add($"Settings: {services.SettingsPath}");
        About.Add($"Logs: {services.LogsFolder}");
        loading = false;
    }

    private void UpdateCacheText()
    {
        var used = services.Images.SizeBytes();
        CacheText = $"{services.Images.Count()} images, {used / 1024.0 / 1024.0:0.0} MB in {services.Images.Folder}";
    }

    partial void OnFrameRateChanged(Choice<FrameRateChoice>? value)
    {
        if (!loading && value is not null)
        {
            Save(s => s with { SendFrameRate = value.Value });
        }
    }

    partial void OnCacheLimitChanged(Choice<long>? value)
    {
        if (!loading && value is not null)
        {
            Save(s => s with { ImageCacheBytes = value.Value });
            services.Images.Trim();
            UpdateCacheText();
        }
    }

    private void Save(Func<Core.Settings.AppSettings, Core.Settings.AppSettings> change) =>
        Message = services.UpdateSettings(change);

    [RelayCommand]
    private async Task ChooseGameFolder()
    {
        var folder = await DialogService.PickFolderAsync("Choose the Deadlock folder", GameFolder);
        if (folder is null)
        {
            return;
        }

        var check = GameService.Validate(folder);
        if (!check.IsSuccess)
        {
            Message = check.Error;
            return;
        }

        Save(s => s with { GameFolder = check.Value!.InstallFolder });
        await ReopenGame();
    }

    [RelayCommand]
    private async Task DetectGame()
    {
        Save(s => s with { GameFolder = null });
        await ReopenGame();
    }

    private async Task ReopenGame()
    {
        Busy = true;
        Message = "Opening the game";
        await main.OpenGameAsync();

        Busy = false;
        Message = services.Game.State.IsOpen ? $"Opened build {services.Game.State.Install!.Build}." : services.Game.State.Problem;
        Load();
    }

    [RelayCommand]
    private async Task ChooseExportFolder()
    {
        var folder = await DialogService.PickFolderAsync("Choose where exports go", ExportFolder);
        if (folder is not null)
        {
            Save(s => s with { ExportFolder = folder });
            ExportFolder = folder;
        }
    }

    [RelayCommand]
    private void OpenExportFolder()
    {
        Directory.CreateDirectory(ExportFolder);
        Shell.OpenFolder(ExportFolder);
    }

    [RelayCommand]
    private async Task ChooseBlender()
    {
        var exe = await DialogService.PickExeAsync("Choose blender.exe", BlenderExe);
        if (exe is not null)
        {
            Save(s => s with { BlenderPath = exe });
            BlenderExe = exe;
            Blender.FindBlender();
        }
    }

    [RelayCommand]
    private void ClearCache()
    {
        services.Images.Clear();
        UpdateCacheText();
        Message = "The image cache is empty; portraits are decoded again as they come into view.";
    }

    [RelayCommand]
    private void OpenLogs() => Shell.OpenFolder(services.LogsFolder);

    [RelayCommand]
    private static void OpenSource() => Shell.OpenUrl(Branding.RepositoryUrl);

    [RelayCommand]
    private void OpenNotices()
    {
        var notices = Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.md");
        if (File.Exists(notices))
        {
            Shell.ShowFile(notices);
        }
        else
        {
            Message = $"{notices} is missing.";
        }
    }
}
