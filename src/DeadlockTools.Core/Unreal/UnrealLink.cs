using DeadlockTools.Core.Editors;

namespace DeadlockTools.Core.Unreal;

/// <summary>
/// The connection file the Unreal plugin's listener writes (%LOCALAPPDATA%\DeadlockTools\unreal.json): the port on
/// 127.0.0.1 and the token every request must carry. Protocol 1 is described in the plugin's listener.py; it has the
/// same shape as the Blender add-on's.
/// </summary>
public sealed record UnrealConnection(
    int Protocol, int Port, string Token, int Pid, string? PluginVersion, string? EngineVersion, string? Project, string? ProjectFile, string? StartedUtc)
    : IEditorConnection
{
    public const string FileName = "unreal.json";

    internal static EditorWords Words { get; } = new("Unreal Engine", "plugin", "Output Log", static (message, inner) => new UnrealLinkException(message, inner));

    public static string DefaultPath => Path.Combine(Branding.DataFolder, FileName);

    /// <summary>Reads the connection file. Throws <see cref="UnrealLinkException"/> with a plain reason.</summary>
    public static UnrealConnection Read(string path) => EditorClient.ReadConnection<UnrealConnection>(path, Words,
        $"Open a project that has the {Branding.ProductName} plugin ({Branding.ExeName} unreal install <project.uproject>).");

    /// <summary>True when the process that wrote the file still runs. A stale file is left by an editor that crashed.</summary>
    public bool ProcessRuns() => EditorClient.ProcessRuns(Pid);
}

public sealed class UnrealLinkException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record UnrealStatus(int Protocol, string? PluginVersion, string? EngineVersion, string? Project, int Queued, bool Busy);

/// <summary>The plugin's answer to an import. Status is imported or failed.</summary>
public sealed record UnrealImportResult : IEditorImportResult
{
    public string Status { get; init; } = "";
    public int? Job { get; init; }
    public string? Hero { get; init; }

    /// <summary>The content folder the assets are in, e.g. /Game/DeadlockTools/Haze.</summary>
    public string? Folder { get; init; }
    public string? SkeletalMesh { get; init; }

    /// <summary>Instead of a skeletal mesh, for a prop the game gives no skeleton.</summary>
    public string? StaticMesh { get; init; }
    public string? Skeleton { get; init; }
    public int Animations { get; init; }
    public int Materials { get; init; }
    public int Textures { get; init; }
    public int Assets { get; init; }

    /// <summary>True when the hero was there already and its assets were updated in place.</summary>
    public bool Updated { get; init; }
    public double? Fps { get; init; }
    public double? Seconds { get; init; }
    public string? Error { get; init; }
    public List<string> Warnings { get; init; } = [];

    public bool Imported => Status == "imported";

    /// <summary>One line for the interface and the command line.</summary>
    public string Describe() =>
        $"{(Updated ? "Updated" : "Imported")} {Hero} in {Folder}: 1 {(StaticMesh is null ? "skeletal" : "static")} mesh, {Animations} animation{(Animations == 1 ? "" : "s")}, " +
        $"{Materials} material{(Materials == 1 ? "" : "s")}, {Textures} texture{(Textures == 1 ? "" : "s")}";
}

/// <summary>Talks to the plugin's listener on 127.0.0.1. The plugin imports on the editor's game thread.</summary>
public sealed class UnrealLink(HttpClient http, UnrealConnection connection)
{
    /// <summary>The content folder heroes go under unless another is given.</summary>
    public const string DefaultDestination = "/Game/DeadlockTools";

    /// <summary>How long a send waits in all: a first import also compiles the hero's shaders.</summary>
    public static readonly TimeSpan ImportTimeout = TimeSpan.FromMinutes(20);

    private readonly EditorClient client = new(http, connection, UnrealConnection.Words);

    public UnrealConnection Connection => connection;

    public Task<UnrealStatus> StatusAsync(CancellationToken ct) => client.GetAsync<UnrealStatus>("/v1/status", ct);

    /// <summary>Sends a package's manifest.json and waits until Unreal has imported it, or answered why not.</summary>
    /// <param name="destination">A content folder under /Game; null for <see cref="DefaultDestination"/>.</param>
    public Task<UnrealImportResult> ImportAsync(string manifestPath, string? destination, IProgress<string>? progress, CancellationToken ct) =>
        client.ImportAsync<UnrealImportResult>(manifestPath, destination is { Length: > 0 } ? destination : DefaultDestination, ImportTimeout, progress, ct);
}
