using DeadlockTools.Core.Unity;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>The open Unity project with the package, if there is one, and sending packages to it.</summary>
public sealed class UnityService(ILoggerFactory loggers, string? connectionPath = null)
    : EditorService("Unity", connectionPath ?? UnityConnection.DefaultPath, loggers.CreateLogger("unity"))
{
    /// <summary>Sends a package and waits for Unity's answer.</summary>
    public async Task<UnityImportResult> SendAsync(string manifestPath, IProgress<string>? progress, CancellationToken ct)
    {
        var link = new UnityLink(Http, UnityConnection.Read(ConnectionPath));
        Logger.LogInformation("Sending {Manifest} to Unity ({Project}) on port {Port}", manifestPath, link.Connection.Project, link.Connection.Port);
        var result = await link.ImportAsync(manifestPath, null, progress, ct).ConfigureAwait(false);
        Logger.LogInformation("Unity answered {Status}: {Detail}", result.Status, result.Imported ? result.Describe() : result.Error ?? "");
        return result;
    }

    protected override async Task<EditorState> AskAsync(CancellationToken ct)
    {
        var connection = UnityConnection.Read(ConnectionPath);
        if (!connection.ProcessRuns())
        {
            return Closed(connection.Pid, connection.ProjectFile);
        }

        var status = await new UnityLink(Http, connection).StatusAsync(ct).ConfigureAwait(false);
        var package = status.PluginVersion ?? connection.PluginVersion;
        return new EditorState(true,
            $"Unity {status.EngineVersion ?? connection.EngineVersion}, project {status.Project ?? connection.Project}, package {package}", null, connection.ProjectFile, package);
    }
}
