using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Compatibility;

namespace DeadlockTools.App.ViewModels;

public enum Tone
{
    Neutral,
    Good,
    Warning,
    Error,
}

/// <summary>The state of the game, the add-on and the last exports at a glance.</summary>
public sealed partial class HomeViewModel : ObservableObject
{
    private readonly AppServices services;
    private readonly MainViewModel main;

    public HomeViewModel(AppServices services, MainViewModel main)
    {
        this.services = services;
        this.main = main;
        Blender = new BlenderPanelViewModel(services);
        services.Exports.JobFinished += (_, _) => RefreshExports();
    }

    public BlenderPanelViewModel Blender { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameTone))]
    private bool gameBusy = true;

    [ObservableProperty]
    private string gameTitle = "Looking for Deadlock";

    [ObservableProperty]
    private string? gameDetail;

    [ObservableProperty]
    private string? compatibility;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameTone))]
    private Tone gameState = Tone.Neutral;

    public Tone GameTone => GameBusy ? Tone.Neutral : GameState;

    public ObservableCollection<ExportedPackage> RecentExports { get; } = [];

    [ObservableProperty]
    private bool hasRecentExports;

    public async Task OpenGameAsync()
    {
        GameBusy = true;
        GameTitle = "Looking for Deadlock";
        GameDetail = null;
        Compatibility = null;
        var state = await services.Game.OpenAsync(services.Settings.GameFolder, CancellationToken.None);
        GameBusy = false;
        if (!state.IsOpen)
        {
            GameState = Tone.Error;
            GameTitle = "Deadlock was not found";
            GameDetail = state.Problem;
            return;
        }

        var install = state.Install!;
        GameTitle = $"Deadlock build {install.Build}";
        GameDetail = install.InstallFolder;
        if (state.Overrides?.File is { } overrides)
        {
            Compatibility = $"{Core.Compatibility.Compatibility.Describe(install.Build, overrides.LastTestedBuild)} Data revision {overrides.Revision} ({state.Overrides.Source}).";
            GameState = state.Build == BuildStatus.Tested ? Tone.Good : Tone.Warning;
        }
        else
        {
            Compatibility = "No valid overrides.json: the tested build is unknown.";
            GameState = Tone.Warning;
        }

        RefreshExports();
    }

    public void RefreshExports()
    {
        RecentExports.Clear();
        foreach (var package in ExportHistory.Scan(services.Settings.ExportFolder, out _).Take(4))
        {
            RecentExports.Add(package);
        }

        HasRecentExports = RecentExports.Count > 0;
    }

    [RelayCommand]
    private void BrowseCharacters() => main.ShowPage(1);

    [RelayCommand]
    private void OpenSettings() => main.ShowPage(3);

    [RelayCommand]
    private static void OpenFolder(ExportedPackage package) => Shell.OpenFolder(package.Folder);
}

/// <summary>The add-on's connection, and installing it. Used on Home, in the first run and in Settings.</summary>
public sealed partial class BlenderPanelViewModel : ObservableObject
{
    private readonly AppServices services;

    public BlenderPanelViewModel(AppServices services)
    {
        this.services = services;
        services.Blender.StateChanged += (_, state) => MainViewModel.Post(() => Apply(state));
        Apply(services.Blender.State);
        FindBlender();
    }

    [ObservableProperty]
    private bool connected;

    [ObservableProperty]
    private string summary = "";

    [ObservableProperty]
    private string? problem;

    [ObservableProperty]
    private string? blenderPath;

    [ObservableProperty]
    private string? blenderProblem;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool installing;

    [ObservableProperty]
    private string? installMessage;

    [ObservableProperty]
    private Tone installTone;

    /// <summary>What Blender printed while installing, for the log and the report.</summary>
    [ObservableProperty]
    private string? installOutput;

    public Tone Tone => Connected ? Tone.Good : Tone.Warning;

    private void Apply(BlenderState state)
    {
        Connected = state.Connected;
        Summary = state.Connected ? $"Connected: {state.Summary}" : state.Summary;
        Problem = state.Problem;
        OnPropertyChanged(nameof(Tone));
    }

    public void FindBlender()
    {
        BlenderPath = AddonInstaller.FindBlender(services.Settings.BlenderPath, out var problem);
        BlenderProblem = problem;
        InstallCommand.NotifyCanExecuteChanged();
    }

    private bool CanInstall() => !Installing && BlenderPath is not null;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        var source = AddonInstaller.FindAddonSource();
        if (source is null)
        {
            InstallTone = Tone.Error;
            InstallMessage = $"The add-on's files (blender/{AddonInstaller.AddonFolderName}) are missing next to the app. Reinstall the app.";
            return;
        }

        Installing = true;
        InstallTone = Tone.Neutral;
        InstallMessage = "Installing into Blender";
        try
        {
            var progress = new Progress<string>(step => InstallMessage = step);
            var result = await AddonInstaller.InstallAsync(BlenderPath!, source, progress, CancellationToken.None);
            InstallOutput = result.Output;
            InstallTone = result.Installed ? Tone.Good : Tone.Error;
            InstallMessage = result.Message;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            InstallTone = Tone.Error;
            InstallMessage = $"Blender could not be run: {e.Message}";
        }
        finally
        {
            Installing = false;
        }

        await services.Blender.RefreshAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task CheckAsync() => Apply(await services.Blender.RefreshAsync(CancellationToken.None));
}

/// <summary>Opens folders and files with Windows' own handlers.</summary>
public static class Shell
{
    public static void OpenFolder(string folder)
    {
        if (Directory.Exists(folder))
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = false });
        }
    }

    /// <summary>Opens Explorer with the file selected.</summary>
    public static void ShowFile(string file)
    {
        if (File.Exists(file))
        {
            // Explorer wants the quotes around the path only, after the comma.
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = false });
        }
    }
}
