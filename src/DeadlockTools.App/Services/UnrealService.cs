using DeadlockTools.Core.Unreal;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>The open Unreal Engine project with the plugin, if there is one, and sending packages to it.</summary>
public sealed class UnrealService(ILoggerFactory loggers, string? connectionPath = null)
    : EditorService("Unreal Engine", connectionPath ?? UnrealConnection.DefaultPath, loggers.CreateLogger("unreal"))
{
    /// <summary>Sends a package and waits for Unreal's answer.</summary>
    public async Task<UnrealImportResult> SendAsync(string manifestPath, IProgress<string>? progress, CancellationToken ct)
    {
        var link = new UnrealLink(Http, UnrealConnection.Read(ConnectionPath));
        Logger.LogInformation("Sending {Manifest} to Unreal Engine ({Project}) on port {Port}", manifestPath, link.Connection.Project, link.Connection.Port);
        var result = await link.ImportAsync(manifestPath, null, progress, ct).ConfigureAwait(false);
        Logger.LogInformation("Unreal Engine answered {Status}: {Detail}", result.Status, result.Imported ? result.Describe() : result.Error ?? "");
        return result;
    }

    protected override async Task<EditorState> AskAsync(CancellationToken ct)
    {
        var connection = UnrealConnection.Read(ConnectionPath);
        if (!connection.ProcessRuns())
        {
            return Closed(connection.Pid, connection.ProjectFile);
        }

        var status = await new UnrealLink(Http, connection).StatusAsync(ct).ConfigureAwait(false);
        var plugin = status.PluginVersion ?? connection.PluginVersion;
        return new EditorState(true,
            $"Unreal Engine {status.EngineVersion ?? connection.EngineVersion}, project {status.Project ?? connection.Project}, plugin {plugin}", null, connection.ProjectFile, plugin);
    }
}
