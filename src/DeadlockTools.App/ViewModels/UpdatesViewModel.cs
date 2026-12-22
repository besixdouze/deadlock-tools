using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core;
using DeadlockTools.Core.Updates;

namespace DeadlockTools.App.ViewModels;

/// <summary>New versions of the app, for the Updates panel in Settings and the notice on Home.</summary>
public sealed partial class UpdatesViewModel : ObservableObject
{
    private readonly AppServices services;
    private readonly MainViewModel main;
    private readonly UpdateService updates;
    private CancellationTokenSource? download;

    public UpdatesViewModel(AppServices services, MainViewModel main)
    {
        this.services = services;
        this.main = main;
        updates = services.Updates;
        checkAtStart = services.Settings.CheckForUpdates;
        Status = updates.IsInstalled
            ? "Not checked yet."
            : $"Updates work in the installed app. This copy runs from {AppContext.BaseDirectory.TrimEnd('\\')}, so it cannot update itself.";
    }

    public bool IsInstalled => updates.IsInstalled;

    public string CurrentVersion => $"{Branding.ProductName} {updates.CurrentVersion}";

    public string SourceText => $"Looks for new versions in {updates.Source.Description}." +
                                (updates.SourceProblem is { } problem ? $" {problem}" : "");

    public bool CanOpenReleases => updates.Source.Kind == UpdateSourceKind.GitHubReleases;

    [ObservableProperty]
    private string status;

    [ObservableProperty]
    private Tone tone = Tone.Neutral;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(DownloadCommand))]
    [NotifyPropertyChangedFor(nameof(Busy), nameof(SidebarText))]
    private bool checking;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(DownloadCommand), nameof(CancelCommand))]
    [NotifyPropertyChangedFor(nameof(Busy), nameof(ShowDownload), nameof(SidebarText))]
    private bool downloading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarText))]
    private int progress;

    /// <summary>The last check found nothing newer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarText))]
    private bool upToDate;

    /// <summary>The newer version found, until it is installed.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    [NotifyPropertyChangedFor(nameof(HasOffer), nameof(OfferTitle), nameof(OfferNotes), nameof(ShowNotice), nameof(ShowDownload), nameof(SidebarText))]
    private UpdateOffer? offer;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestartCommand), nameof(DownloadCommand))]
    [NotifyPropertyChangedFor(nameof(ShowNotice), nameof(ShowDownload), nameof(SidebarText))]
    private bool readyToRestart;

    [ObservableProperty]
    private bool checkAtStart;

    public bool Busy => Checking || Downloading;

    /// <summary>The sidebar button's words: what pressing it does now, or what it is doing.</summary>
    public string SidebarText =>
        !IsInstalled ? "Updates"
        : Checking ? "Checking…"
        : Downloading ? $"Downloading {Progress}%"
        : ReadyToRestart ? "Restart to update"
        : Offer is not null ? $"Update to {Offer.Version}"
        : UpToDate ? "Up to date"
        : "Check for updates";

    public bool HasOffer => Offer is not null;

    /// <summary>The Download button shows while a found version is not downloaded yet.</summary>
    public bool ShowDownload => Offer is not null && !ReadyToRestart && !Downloading;

    /// <summary>Home shows a notice while a newer version waits.</summary>
    public bool ShowNotice => Offer is not null;

    public string OfferTitle => Offer is null ? "" : $"{Branding.ProductName} {Offer.Version} is available";

    public string OfferNotes => Offer?.Notes is { Length: > 0 } notes
        ? PlainText.FromMarkdown(notes)
        : "This release has no notes.";

    partial void OnCheckAtStartChanged(bool value)
    {
        if (services.UpdateSettings(s => s with { CheckForUpdates = value }) is { } problem)
        {
            (Status, Tone) = (problem, Tone.Warning);
        }
    }

    /// <summary>The check at start: quiet, installed copies only, and only when the setting is on.</summary>
    public async Task CheckAtStartAsync()
    {
        if (IsInstalled && services.Settings.CheckForUpdates)
        {
            await CheckAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        Checking = true;
        Tone = Tone.Neutral;
        Status = "Checking for a new version…";
        try
        {
            var found = await updates.CheckAsync(CancellationToken.None);
            Offer = found;
            UpToDate = found is null;
            ReadyToRestart = false;
            (Status, Tone) = found is null
                ? ($"You have the newest version. Checked at {DateTime.Now:t}.", Tone.Good)
                : ($"Version {found.Version} is available ({FormatSize(found.Size)}).", Tone.Neutral);
        }
        catch (Exception e)
        {
            (Status, Tone) = (updates.Explain(e), Tone.Warning);
        }
        finally
        {
            Checking = false;
        }
    }

    private bool CanCheck() => IsInstalled && !Busy;

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadAsync()
    {
        download = new CancellationTokenSource();
        Downloading = true;
        Progress = 0;
        Tone = Tone.Neutral;
        Status = $"Downloading {Offer!.Version}…";
        try
        {
            await updates.DownloadAsync(p => MainViewModel.Post(() => Progress = p), download.Token);
            ReadyToRestart = true;
            (Status, Tone) = ($"{Offer.Version} is downloaded and verified. Restart to finish; otherwise it installs the next time the app starts.", Tone.Good);
        }
        catch (OperationCanceledException)
        {
            (Status, Tone) = ("Download cancelled.", Tone.Neutral);
        }
        catch (Exception e)
        {
            (Status, Tone) = (updates.Explain(e), Tone.Warning);
        }
        finally
        {
            Downloading = false;
            download.Dispose();
            download = null;
        }
    }

    private bool CanDownload() => IsInstalled && Offer is not null && !Busy && !ReadyToRestart;

    [RelayCommand(CanExecute = nameof(Downloading))]
    private void Cancel() => download?.Cancel();

    [RelayCommand(CanExecute = nameof(ReadyToRestart))]
    private void Restart()
    {
        if (services.Exports.Jobs.Any(static j => j.IsActive))
        {
            (Status, Tone) = ("An export is still running. Restart when it finishes.", Tone.Warning);
            return;
        }

        try
        {
            updates.ApplyWhenClosed();
        }
        catch (Exception e)
        {
            (Status, Tone) = (updates.Explain(e), Tone.Warning);
            return;
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    /// <summary>The sidebar button: restart, download, or check, whichever comes next. A copy that cannot update
    /// itself opens Settings, which says why.</summary>
    [RelayCommand]
    private async Task SidebarAsync()
    {
        if (!IsInstalled)
        {
            main.ShowSettings(SettingsSection.Application);
        }
        else if (ReadyToRestart)
        {
            Restart();
        }
        else if (Busy)
        {
            main.ShowSettings(SettingsSection.Application);
        }
        else if (Offer is not null)
        {
            await DownloadAsync();
        }
        else
        {
            await CheckAsync();
        }
    }

    [RelayCommand]
    private void OpenReleases() => Shell.OpenUrl($"{updates.Source.Location}/releases");

    [RelayCommand]
    private void OpenSettings() => main.ShowSettings(SettingsSection.Application);

    private static string FormatSize(long bytes) => bytes >= 1_000_000 ? $"{bytes / 1_000_000.0:0} MB" : $"{bytes / 1000.0:0} KB";
}
