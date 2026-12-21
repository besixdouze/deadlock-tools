using DeadlockTools.Core;
using DeadlockTools.Core.Updates;
using Microsoft.Extensions.Logging;
using Velopack;
using Velopack.Exceptions;
using Velopack.Sources;

namespace DeadlockTools.App.Services;

/// <summary>A newer version found by <see cref="UpdateService.CheckAsync"/>.</summary>
public sealed record UpdateOffer(string Version, string? Notes, long Size);

/// <summary>
/// Finds, downloads and applies new versions with Velopack. Velopack checks each download's SHA-256 against the
/// release feed before using it, and the installer swaps the whole app folder, so a failed update leaves the old
/// version in place. Settings, the index and exports live outside the install folder and are never touched.
/// Only an installed copy can update itself; a build run from the source folder says so.
/// </summary>
public sealed class UpdateService
{
    private readonly ILogger logger;
    private readonly UpdateManager? manager;
    private UpdateInfo? found;

    public UpdateService(ILoggerFactory loggers)
    {
        logger = loggers.CreateLogger("updates");
        Source = UpdateSource.Resolve(Environment.GetEnvironmentVariable(UpdateSource.Variable), Branding.RepositoryUrl, out var problem);
        SourceProblem = problem;
        if (problem is not null)
        {
            logger.LogWarning("{Problem}", problem);
        }

        try
        {
            IUpdateSource source = Source.Kind switch
            {
                UpdateSourceKind.GitHubReleases => new GithubSource(Source.Location, null, false, null),
                UpdateSourceKind.WebFeed => new SimpleWebSource(Source.Location, null, 30),
                _ => new SimpleFileSource(new DirectoryInfo(Source.Location)),
            };
            manager = new UpdateManager(source, null, null);
            IsInstalled = manager.IsInstalled;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Updates are off: Velopack could not start");
        }

        CurrentVersion = manager?.CurrentVersion?.ToString() ?? Branding.AppVersion;
        logger.LogInformation("Version {Version}, {Installed}; updates from {Source}", CurrentVersion,
            IsInstalled ? "installed" : "not installed (updates off)", Source.Description);
    }

    public UpdateSource Source { get; }

    public string? SourceProblem { get; }

    /// <summary>True for a copy the installer put in place; only those can update themselves.</summary>
    public bool IsInstalled { get; }

    public string CurrentVersion { get; }

    /// <summary>The newer version, or null when this one is the newest.</summary>
    public async Task<UpdateOffer?> CheckAsync(CancellationToken cancel)
    {
        var updates = await Task.Run(() => Manager.CheckForUpdatesAsync(), cancel).ConfigureAwait(false);
        found = updates;
        if (updates is null)
        {
            logger.LogInformation("Checked {Source}: {Version} is the newest", Source.Description, CurrentVersion);
            return null;
        }

        var target = updates.TargetFullRelease;
        logger.LogInformation("Checked {Source}: {Version} is available ({Size} bytes)", Source.Description, target.Version, target.Size);
        return new UpdateOffer(target.Version.ToString(), target.NotesMarkdown, target.Size);
    }

    /// <summary>Downloads the version <see cref="CheckAsync"/> found and checks it; progress is 0 to 100.</summary>
    public async Task DownloadAsync(Action<int> progress, CancellationToken cancel)
    {
        var updates = found ?? throw new InvalidOperationException("Check for updates first.");
        await Task.Run(() => Manager.DownloadUpdatesAsync(updates, progress, cancel), cancel).ConfigureAwait(false);
        logger.LogInformation("Downloaded and verified {Version}", updates.TargetFullRelease.Version);
    }

    /// <summary>
    /// Starts Velopack's updater, which waits for the app to exit, swaps in the downloaded version and starts it.
    /// The caller then closes the app normally.
    /// </summary>
    public void ApplyWhenClosed()
    {
        var updates = found ?? throw new InvalidOperationException("Download the update first.");
        logger.LogInformation("Restarting into {Version}", updates.TargetFullRelease.Version);
        Manager.WaitExitThenApplyUpdates(updates.TargetFullRelease, false, true, []);
    }

    /// <summary>Plain words for a failed check or download.</summary>
    public string Explain(Exception e)
    {
        logger.LogWarning(e, "Update failed");
        return e switch
        {
            ChecksumFailedException => "The download did not match the release's checksum, so nothing was installed. Try again later.",
            AcquireLockFailedException => "Another copy of the app is updating. Close it and try again.",
            NotInstalledException or InvalidOperationException { Message: NotInstalledText } => NotInstalledText,
            HttpRequestException http => $"Could not reach {Source.Description}: {http.Message}",
            _ => $"The update failed: {e.Message}",
        };
    }

    private const string NotInstalledText = "This copy was not installed with the installer, so it cannot update itself.";

    private UpdateManager Manager => manager is not null && IsInstalled
        ? manager
        : throw new InvalidOperationException(NotInstalledText);
}
