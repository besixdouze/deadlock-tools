using DeadlockTools.Core.Editors;

namespace DeadlockTools.Core.Unity;

/// <summary>
/// The connection file the Unity package's listener writes (%LOCALAPPDATA%\DeadlockTools\unity.json). Protocol 1 is
/// described in the package's Listener.cs; it is the Unreal plugin's.
/// </summary>
public sealed record UnityConnection(
    int Protocol, int Port, string Token, int Pid, string? PluginVersion, string? EngineVersion, string? Project, string? ProjectFile, string? StartedUtc)
    : IEditorConnection
{
    public const string FileName = "unity.json";

    internal static EditorWords Words { get; } = new("Unity", "package", "Console", static (message, inner) => new UnityLinkException(message, inner));

    public static string DefaultPath => Path.Combine(Branding.DataFolder, FileName);

    /// <summary>Reads the connection file. Throws <see cref="UnityLinkException"/> with a plain reason.</summary>
    public static UnityConnection Read(string path) => EditorClient.ReadConnection<UnityConnection>(path, Words,
        $"Open a project that has the {Branding.ProductName} package ({Branding.ExeName} unity install <project folder>).");

    /// <summary>True when the process that wrote the file still runs. A stale file is left by an editor that crashed.</summary>
    public bool ProcessRuns() => EditorClient.ProcessRuns(Pid);
}

public sealed class UnityLinkException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record UnityStatus(int Protocol, string? PluginVersion, string? EngineVersion, string? Project, int Queued, bool Busy);

/// <summary>The package's answer to an import. Status is imported or failed.</summary>
public sealed record UnityImportResult : IEditorImportResult
{
    public string Status { get; init; } = "";
    public int? Job { get; init; }
    public string? Hero { get; init; }

    /// <summary>The folder the assets are in, e.g. Assets/DeadlockTools/Haze.</summary>
    public string? Folder { get; init; }

    /// <summary>The hero to drag into a scene; it also holds the meshes, the avatar and the clips.</summary>
    public string? Prefab { get; init; }
    public int Meshes { get; init; }
    public int Animations { get; init; }
    public int Materials { get; init; }
    public int Textures { get; init; }

    /// <summary>What the materials were made for, e.g. "Universal Render Pipeline".</summary>
    public string? RenderPipeline { get; init; }

    /// <summary>True when the hero was there already and its assets were updated in place.</summary>
    public bool Updated { get; init; }
    public double? Seconds { get; init; }
    public string? Error { get; init; }
    public List<string> Warnings { get; init; } = [];

    public bool Imported => Status == "imported";

    /// <summary>One line for the interface and the command line.</summary>
    public string Describe() =>
        $"{(Updated ? "Updated" : "Imported")} {Hero} in {Folder}: 1 prefab, {Animations} clip{(Animations == 1 ? "" : "s")}, " +
        $"{Materials} material{(Materials == 1 ? "" : "s")}, {Textures} texture{(Textures == 1 ? "" : "s")}";
}

/// <summary>Talks to the package's listener on 127.0.0.1. The package imports on the editor's main thread.</summary>
public sealed class UnityLink(HttpClient http, UnityConnection connection)
{
    /// <summary>The project folder heroes go under unless another is given.</summary>
    public const string DefaultDestination = "Assets/DeadlockTools";

    /// <summary>How long a send waits in all: a first import also compresses the hero's textures.</summary>
    public static readonly TimeSpan ImportTimeout = TimeSpan.FromMinutes(20);

    private readonly EditorClient client = new(http, connection, UnityConnection.Words);

    public UnityConnection Connection => connection;

    public Task<UnityStatus> StatusAsync(CancellationToken ct) => client.GetAsync<UnityStatus>("/v1/status", ct);

    /// <summary>Sends a package's manifest.json and waits until Unity has imported it, or answered why not.</summary>
    /// <param name="destination">A folder under Assets; null for <see cref="DefaultDestination"/>.</param>
    public Task<UnityImportResult> ImportAsync(string manifestPath, string? destination, IProgress<string>? progress, CancellationToken ct) =>
        client.ImportAsync<UnityImportResult>(manifestPath, destination is { Length: > 0 } ? destination : DefaultDestination, ImportTimeout, progress, ct);
}
