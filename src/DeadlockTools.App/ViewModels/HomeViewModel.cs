using System.Collections.ObjectModel;
using System.Data.Common;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Index;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.ViewModels;

public enum Tone
{
    Neutral,
    Good,
    Warning,
    Error,
}

/// <summary>A hero the last patch touched, and its card when the Characters list has it.</summary>
public sealed record ChangedHeroViewModel(string Name, string What, HeroCardViewModel? Card)
{
    public bool CanOpen => Card is not null;
}

/// <summary>The game, what the last patch changed, recent heroes, the add-on and the last exports at a glance.</summary>
public sealed partial class HomeViewModel : ObservableObject, IDisposable
{
    /// <summary>Heroes listed under a change before "and N more".</summary>
    private const int ChangedHeroesShown = 10;

    private readonly AppServices services;
    private readonly MainViewModel main;
    private readonly ILogger logger;
    private readonly CancellationTokenSource closing = new();

    public UpdatesViewModel Updates => main.Updates;

    public HomeViewModel(AppServices services, MainViewModel main)
    {
        this.services = services;
        this.main = main;
        logger = services.Loggers.CreateLogger("home");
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

    public ObservableCollection<HeroCardViewModel> RecentHeroes { get; } = [];

    [ObservableProperty]
    private bool hasRecentHeroes;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyPropertyChangedFor(nameof(ChangesTone))]
    private bool scanning;

    [ObservableProperty]
    private string changesTitle = "Not checked yet";

    /// <summary>The scan's current step while it runs; then the build, file count and date.</summary>
    [ObservableProperty]
    private string? changesDetail;

    /// <summary>Files changed per kind, one kind a line.</summary>
    [ObservableProperty]
    private string? changesKinds;

    [ObservableProperty]
    private string? changesNote;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangesTone))]
    private Tone changesState = Tone.Neutral;

    public Tone ChangesTone => Scanning ? Tone.Neutral : ChangesState;

    public ObservableCollection<ChangedHeroViewModel> ChangedHeroes { get; } = [];

    [ObservableProperty]
    private string? moreChangedHeroes;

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

    /// <summary>Shows the heroes the user opened last, once the Characters list has their cards.</summary>
    public void RefreshRecentHeroes()
    {
        RecentHeroes.Clear();
        foreach (var id in services.Settings.RecentHeroes)
        {
            if (main.Characters.Find(id) is { } card)
            {
                RecentHeroes.Add(card);
            }
        }

        HasRecentHeroes = RecentHeroes.Count > 0;
    }

    private bool CanScan() => !Scanning;

    /// <summary>Brings the asset index up to date and shows what the last patch changed.</summary>
    [RelayCommand(CanExecute = nameof(CanScan))]
    public async Task ScanAsync()
    {
        if (Scanning)
        {
            return;
        }

        Scanning = true;
        ChangesTitle = "Checking the game files for changes";
        ChangesDetail = null;
        ChangesKinds = null;
        ChangesNote = null;
        ChangedHeroes.Clear();
        MoreChangedHeroes = null;
        var done = false;
        var progress = new Progress<JobProgress>(p =>
        {
            if (!done)
            {
                ChangesDetail = p.ToString();
            }
        });

        try
        {
            var report = await services.Game.RefreshIndexAsync(progress, closing.Token);
            done = true;
            Show(report);
        }
        catch (OperationCanceledException)
        {
            done = true;
            ChangesState = Tone.Neutral;
            ChangesTitle = "The check was cancelled";
            ChangesDetail = null;
        }
        catch (Exception e) when (e is AssetFailureException or IOException or DbException or UnauthorizedAccessException or InvalidOperationException)
        {
            done = true;
            logger.LogError(e, "Checking the game files for changes failed");
            ChangesState = Tone.Error;
            ChangesTitle = "The game files could not be checked";
            ChangesDetail = null;
            ChangesNote = e is AssetFailureException failure ? $"{FailureKinds.Describe(failure.Kind)}: {failure.Message}" : e.Message;
        }
        finally
        {
            Scanning = false;
        }
    }

    private void Show(IndexReport report)
    {
        var latest = report.Latest;
        var notes = new List<string>();
        ChangesState = Tone.Neutral;
        if (report.LastChange is { } last)
        {
            ChangesTitle = last.FromBuild is { } from && from != last.ToBuild ? $"Build {from} to build {last.ToBuild}" : $"Changes within build {last.ToBuild}";
            ChangesDetail = $"{last.Changes.Count:N0} files changed; found {last.ScannedUtc.ToLocalTime():g}.";
            ChangesKinds = string.Join(Environment.NewLine, last.CountsByKind().Select(DescribeKind));
            var heroes = last.Heroes.OrderBy(static h => h.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (var hero in heroes.Take(ChangedHeroesShown))
            {
                ChangedHeroes.Add(new ChangedHeroViewModel(hero.Name, hero.What, main.Characters.Find(hero.HeroId)));
            }

            MoreChangedHeroes = heroes.Count > ChangedHeroesShown ? $"and {heroes.Count - ChangedHeroesShown} more heroes" : null;
            if (heroes.Count == 0)
            {
                notes.Add("No hero is affected.");
            }

            if (last.ChangedArchives.Count > 0)
            {
                notes.Add($"Archives rewritten: {string.Join(", ", last.ChangedArchives)}.");
            }

            if (last.RefreshId != latest.RefreshId)
            {
                notes.Add($"Checked again {latest.ScannedUtc.ToLocalTime():g}: nothing new since.");
            }
        }
        else if (latest.FirstScan)
        {
            ChangesTitle = $"First scan of build {latest.ToBuild}";
            ChangesDetail = $"{latest.EntryCount:N0} files and {report.Heroes} heroes recorded in {latest.Elapsed.TotalSeconds:0} s. What the next patch changes will show here.";
        }
        else
        {
            ChangesTitle = "Nothing changed since the first scan";
            ChangesDetail = $"Build {latest.ToBuild}, {latest.EntryCount:N0} files, checked in {latest.Elapsed.TotalSeconds:0.0} s. What the next patch changes will show here.";
        }

        if (report.FailedHeroes.Count > 0)
        {
            ChangesState = Tone.Warning;
            notes.Add($"{report.FailedHeroes.Count} released heroes could not be read: {string.Join(", ", report.FailedHeroes.Select(static h => $"{h.Name} ({h.Error})"))}.");
        }

        ChangesNote = notes.Count > 0 ? string.Join(" ", notes) : null;
    }

    private static string DescribeKind((ResourceKind Kind, int Added, int Removed, int Modified) counts)
    {
        var name = counts.Kind switch
        {
            ResourceKind.Model => "Models",
            ResourceKind.Mesh => "Meshes",
            ResourceKind.Skeleton => "Skeletons",
            ResourceKind.Clip => "Clips",
            ResourceKind.AnimGraph => "Animation graphs",
            ResourceKind.Material => "Materials",
            ResourceKind.Texture => "Textures",
            ResourceKind.Data => "Data files",
            ResourceKind.Particle => "Particles",
            ResourceKind.Sound => "Sounds",
            ResourceKind.Interface => "Interface files",
            _ => "Other files",
        };
        var parts = new List<string>(3);
        if (counts.Modified > 0)
        {
            parts.Add($"{counts.Modified:N0} modified");
        }

        if (counts.Added > 0)
        {
            parts.Add($"{counts.Added:N0} added");
        }

        if (counts.Removed > 0)
        {
            parts.Add($"{counts.Removed:N0} removed");
        }

        return $"{name}: {string.Join(", ", parts)}";
    }

    [RelayCommand]
    private void OpenHero(HeroCardViewModel card) => main.OpenHero(card.Hero);

    [RelayCommand]
    private void OpenChangedHero(ChangedHeroViewModel hero)
    {
        if (hero.Card is { } card)
        {
            main.OpenHero(card.Hero);
        }
    }

    public void Dispose()
    {
        closing.Cancel();
        closing.Dispose();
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
    private void BrowseCharacters() => main.ShowPage(main.Characters);

    [RelayCommand]
    private void OpenSettings() => main.ShowSettings(SettingsSection.Installation);

    [RelayCommand]
    private static void OpenFolder(ExportedPackage package) => Shell.OpenFolder(package.Folder);
}

/// <summary>The add-on's connection, and installing it. Used on Home, in the first run and in Settings.</summary>
public sealed partial class BlenderPanelViewModel : ObservableObject
{
    private readonly AppServices services;
    private string? chosenPath;

    public BlenderPanelViewModel(AppServices services)
    {
        this.services = services;
        services.Blender.StateChanged += (_, state) => MainViewModel.Post(() => Apply(state));
        // Chosen on another page: every panel shows the same Blender.
        services.SettingsChanged += (_, settings) => MainViewModel.Post(() =>
        {
            if (settings.BlenderPath != chosenPath)
            {
                FindBlender();
            }
        });
        Apply(services.Blender.State);
        FindBlender();
    }

    [ObservableProperty]
    private bool connected;

    [ObservableProperty]
    private string summary = "";

    [ObservableProperty]
    private string? problem;

    /// <summary>Set while the open Blender runs an older add-on than the one that comes with this app.</summary>
    [ObservableProperty]
    private string? addonNote;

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
        AddonNote = state.Connected && AddonInstaller.ShippedVersion() is { } shipped
            && (!Version.TryParse(state.AddonVersion, out var running) || running < shipped)
            ? $"This Blender runs add-on {state.AddonVersion}; this app comes with {shipped}. Install the add-on again, then restart Blender."
            : null;
        OnPropertyChanged(nameof(Tone));
    }

    public void FindBlender()
    {
        chosenPath = services.Settings.BlenderPath;
        BlenderPath = AddonInstaller.FindBlender(chosenPath, out var problem);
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
    private async Task ChooseBlender()
    {
        if (await DialogService.PickExeAsync("Choose blender.exe", BlenderPath) is { } exe)
        {
            BlenderProblem = services.UpdateSettings(s => s with { BlenderPath = exe });
        }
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

    /// <summary>Opens a web page in the default browser. Only https addresses the app itself names.</summary>
    public static void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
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
