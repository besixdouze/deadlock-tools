using DeadlockTools.Core.Unity;
using DeadlockTools.Core.Unreal;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>Whether a game engine's editor with our plugin is listening, as last checked.</summary>
/// <param name="Connected">The plugin answered a status request.</param>
/// <param name="Summary">One line for the interface, e.g. "Unreal Engine 5.8.4, project MyGame, plugin 0.1.0".</param>
/// <param name="Problem">Why not, in the words of the link's exception.</param>
/// <param name="ProjectFile">The open project; null while none is known.</param>
/// <param name="PluginVersion">The plugin that answered; null while not connected.</param>
public sealed record EditorState(bool Connected, string Summary, string? Problem, string? ProjectFile = null, string? PluginVersion = null)
{
    public static EditorState Unknown { get; } = new(false, "Not checked yet", null);
}

/// <summary>
/// Watches one editor's connection file and asks its listener for the status every few seconds, so the pages offer
/// "Send to Unreal Engine" or "Send to Unity" only while an editor with the plugin is open.
/// </summary>
public abstract class EditorService : IDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(3);

    private readonly CancellationTokenSource stop = new();
    private readonly string name;

    /// <param name="name">The editor as the interface writes it.</param>
    protected EditorService(string name, string connectionPath, ILogger logger)
    {
        this.name = name;
        ConnectionPath = connectionPath;
        Logger = logger;
        _ = WatchAsync(stop.Token);
    }

    protected HttpClient Http { get; } = new() { Timeout = Timeout.InfiniteTimeSpan };

    protected ILogger Logger { get; }

    protected string ConnectionPath { get; }

    public EditorState State { get; private set; } = EditorState.Unknown;

    /// <summary>Raised on a worker thread when <see cref="State"/> changes.</summary>
    public event EventHandler<EditorState>? StateChanged;

    /// <summary>Checks now instead of waiting for the next round.</summary>
    public Task<EditorState> RefreshAsync(CancellationToken ct) => CheckAsync(ct);

    /// <summary>Reads the connection file and asks the listener. The editor's process may have ended without removing the file.</summary>
    protected abstract Task<EditorState> AskAsync(CancellationToken ct);

    protected EditorState Closed(int pid, string? projectFile) =>
        new(false, $"{name} is closed", $"The editor (process {pid}) is no longer running.", projectFile);

    private async Task WatchAsync(CancellationToken ct)
    {
        await Task.Yield(); // the derived class is not built yet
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

    private async Task<EditorState> CheckAsync(CancellationToken ct)
    {
        EditorState next;
        try
        {
            if (!File.Exists(ConnectionPath))
            {
                // The usual state before the editor is opened. The panel says what to do next, so no reason is
                // shown: the link's own message is written for the command line and names a command.
                return Publish(new EditorState(false, $"{name} is not listening", null));
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            next = await AskAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is UnrealLinkException or UnityLinkException or IOException)
        {
            // While the editor imports or compiles it may not answer in time, or the plugin may be rewriting the
            // file; the next round looks again.
            next = new EditorState(false, $"{name} is not listening", e.Message);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            next = new EditorState(false, $"{name} does not answer", e.Message);
        }

        return Publish(next);
    }

    private EditorState Publish(EditorState next)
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
        Http.Dispose();
        stop.Dispose();
        GC.SuppressFinalize(this);
    }
}
