using DeadlockTools.Core.Blender;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>Whether the add-on is listening, as last checked.</summary>
/// <param name="Connected">The add-on answered a status request.</param>
/// <param name="Summary">One line for the interface, e.g. "Blender 5.2.2, add-on 0.1.0".</param>
/// <param name="Problem">Why not, in the words of <see cref="BlenderLinkException"/>.</param>
/// <param name="AddonVersion">The add-on that answered; null while not connected.</param>
public sealed record BlenderState(bool Connected, string Summary, string? Problem, BlenderConnection? Connection, string? AddonVersion = null)
{
    public static BlenderState Unknown { get; } = new(false, "Not checked yet", null, null);
}

/// <summary>
/// Watches the add-on's connection file and asks the listener for its status every few seconds, so the hero
/// screen's main button can say "Send to Blender" only while the add-on is there.
/// </summary>
public sealed class BlenderService : IDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(3);

    private readonly HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly ILogger logger;
    private readonly CancellationTokenSource stop = new();
    private readonly string connectionPath;

    public BlenderService(ILoggerFactory loggers, string? connectionPath = null)
    {
        logger = loggers.CreateLogger("blender");
        this.connectionPath = connectionPath ?? BlenderConnection.DefaultPath;
        _ = WatchAsync(stop.Token);
    }

    public BlenderState State { get; private set; } = BlenderState.Unknown;

    /// <summary>Raised on a worker thread when <see cref="State"/> changes.</summary>
    public event EventHandler<BlenderState>? StateChanged;

    /// <summary>Checks now instead of waiting for the next round.</summary>
    public Task<BlenderState> RefreshAsync(CancellationToken ct) => CheckAsync(ct);

    /// <summary>Sends a package and waits for Blender's answer.</summary>
    public async Task<BlenderImportResult> SendAsync(string manifestPath, BlenderImportOptions options, IProgress<string>? progress, CancellationToken ct)
    {
        var link = new BlenderLink(http, BlenderConnection.Read(connectionPath));
        logger.LogInformation("Sending {Manifest} to Blender on port {Port}", manifestPath, link.Connection.Port);
        var result = await link.ImportAsync(manifestPath, options, progress, ct).ConfigureAwait(false);
        logger.LogInformation("Blender answered {Status}: {Error}", result.Status, result.Error ?? "");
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

    private async Task<BlenderState> CheckAsync(CancellationToken ct)
    {
        BlenderState next;
        try
        {
            if (!File.Exists(connectionPath))
            {
                // The usual state before Blender is opened. The panel says what to do next, so no reason is
                // shown: the link's own message is written for the command line and names a command.
                return Publish(new BlenderState(false, "Blender is not listening", null, null));
            }

            var connection = BlenderConnection.Read(connectionPath);
            if (!connection.ProcessRuns())
            {
                next = new BlenderState(false, "Blender is closed", $"Blender (process {connection.Pid}) is no longer running.", connection);
            }
            else
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var status = await new BlenderLink(http, connection).StatusAsync(timeout.Token).ConfigureAwait(false);
                var addon = status.AddonVersion ?? connection.AddonVersion;
                next = new BlenderState(true, $"Blender {status.BlenderVersion ?? connection.BlenderVersion}, add-on {addon}", null, connection, addon);
            }
        }
        catch (BlenderLinkException e)
        {
            next = new BlenderState(false, "Blender is not listening", e.Message, null);
        }
        catch (IOException e)
        {
            // The add-on may be rewriting the file; the next round reads it again.
            next = new BlenderState(false, "Blender is not listening", e.Message, null);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            next = new BlenderState(false, "Blender does not answer", e.Message, null);
        }

        return Publish(next);
    }

    private BlenderState Publish(BlenderState next)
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
