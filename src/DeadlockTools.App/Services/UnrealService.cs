using DeadlockTools.Core.Unreal;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>Whether the Unreal plugin is listening, as last checked.</summary>
/// <param name="Connected">The plugin answered a status request.</param>
/// <param name="Summary">One line for the interface, e.g. "Unreal Engine 5.8.4, project MyGame, plugin 0.1.0".</param>
/// <param name="Problem">Why not, in the words of <see cref="UnrealLinkException"/>.</param>
/// <param name="PluginVersion">The plugin that answered; null while not connected.</param>
public sealed record UnrealState(bool Connected, string Summary, string? Problem, UnrealConnection? Connection, string? PluginVersion = null)
{
    public static UnrealState Unknown { get; } = new(false, "Not checked yet", null, null);
}

/// <summary>
/// Watches the plugin's connection file and asks the listener for its status every few seconds, so the pages offer
/// "Send to Unreal Engine" only while an editor with the plugin is open.
/// </summary>
public sealed class UnrealService : IDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(3);

    private readonly HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly ILogger logger;
    private readonly CancellationTokenSource stop = new();
    private readonly string connectionPath;

    public UnrealService(ILoggerFactory loggers, string? connectionPath = null)
    {
        logger = loggers.CreateLogger("unreal");
        this.connectionPath = connectionPath ?? UnrealConnection.DefaultPath;
        _ = WatchAsync(stop.Token);
    }

    public UnrealState State { get; private set; } = UnrealState.Unknown;

    /// <summary>Raised on a worker thread when <see cref="State"/> changes.</summary>
    public event EventHandler<UnrealState>? StateChanged;

    /// <summary>Checks now instead of waiting for the next round.</summary>
    public Task<UnrealState> RefreshAsync(CancellationToken ct) => CheckAsync(ct);

    /// <summary>Sends a package and waits for Unreal's answer.</summary>
    public async Task<UnrealImportResult> SendAsync(string manifestPath, IProgress<string>? progress, CancellationToken ct)
    {
        var link = new UnrealLink(http, UnrealConnection.Read(connectionPath));
        logger.LogInformation("Sending {Manifest} to Unreal Engine ({Project}) on port {Port}", manifestPath, link.Connection.Project, link.Connection.Port);
        var result = await link.ImportAsync(manifestPath, null, progress, ct).ConfigureAwait(false);
        logger.LogInformation("Unreal Engine answered {Status}: {Detail}", result.Status, result.Imported ? result.Describe() : result.Error ?? "");
        return result;
    }

    private async Task WatchAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await CheckAsync(ct).ConfigureAwait(false);
                await Task.Delay(CheckInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task<UnrealState> CheckAsync(CancellationToken ct)
    {
        UnrealState next;
        try
        {
            if (!File.Exists(connectionPath))
            {
                // The usual state before the editor is opened. The panel says what to do next, so no reason is
                // shown: the link's own message is written for the command line and names a command.
                return Publish(new UnrealState(false, "Unreal Engine is not listening", null, null));
            }

            var connection = UnrealConnection.Read(connectionPath);
            if (!connection.ProcessRuns())
            {
                next = new UnrealState(false, "Unreal Engine is closed", $"The editor (process {connection.Pid}) is no longer running.", connection);
            }
            else
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var status = await new UnrealLink(http, connection).StatusAsync(timeout.Token).ConfigureAwait(false);
                var plugin = status.PluginVersion ?? connection.PluginVersion;
                next = new UnrealState(true,
                    $"Unreal Engine {status.EngineVersion ?? connection.EngineVersion}, project {status.Project ?? connection.Project}, plugin {plugin}", null, connection, plugin);
            }
        }
        catch (UnrealLinkException e)
        {
            // While the editor imports or compiles it may not answer in time; the file and the process are still there.
            next = new UnrealState(false, "Unreal Engine is not listening", e.Message, null);
        }
        catch (IOException e)
        {
            // The plugin may be rewriting the file; the next round reads it again.
            next = new UnrealState(false, "Unreal Engine is not listening", e.Message, null);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            next = new UnrealState(false, "Unreal Engine does not answer", e.Message, null);
        }

        return Publish(next);
    }

    private UnrealState Publish(UnrealState next)
    {
        if (next != State)
        {
            State = next;
            StateChanged?.Invoke(this, next);
        }

        return next;
    }

    public void Dispose()
    {
        stop.Cancel();
        http.Dispose();
        stop.Dispose();
    }
}
