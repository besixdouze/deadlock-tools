using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeadlockTools.Core.Unreal;

/// <summary>
/// The connection file the Unreal plugin's listener writes (%LOCALAPPDATA%\DeadlockTools\unreal.json): the port on
/// 127.0.0.1 and the token every request must carry. Protocol 1 is described in the plugin's listener.py; it has the
/// same shape as the Blender add-on's.
/// </summary>
public sealed record UnrealConnection(
    int Protocol, int Port, string Token, int Pid, string? PluginVersion, string? EngineVersion, string? Project, string? ProjectFile, string? StartedUtc)
{
    public const string FileName = "unreal.json";
    public const int SupportedProtocol = 1;

    public static string DefaultPath => Path.Combine(Branding.DataFolder, FileName);

    internal static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.Strict,
    };

    /// <summary>Reads the connection file. Throws <see cref="UnrealLinkException"/> with a plain reason.</summary>
    public static UnrealConnection Read(string path)
    {
        if (!File.Exists(path))
        {
            throw new UnrealLinkException(
                $"Unreal Engine is not listening: there is no connection file at {path}. Open a project that has the " +
                $"{Branding.ProductName} plugin ({Branding.ExeName} unreal install <project.uproject>).");
        }

        UnrealConnection? connection;
        try
        {
            connection = JsonSerializer.Deserialize<UnrealConnection>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException e)
        {
            throw new UnrealLinkException($"The connection file {path} is not valid: {e.Message}");
        }

        if (connection is null || connection.Port is <= 0 or > 65535 || string.IsNullOrEmpty(connection.Token))
        {
            throw new UnrealLinkException($"The connection file {path} has no port or token.");
        }

        if (connection.Protocol != SupportedProtocol)
        {
            throw new UnrealLinkException(
                $"The Unreal plugin speaks protocol {connection.Protocol}; this app speaks {SupportedProtocol}. " +
                "Install the plugin that comes with this app.");
        }

        return connection;
    }

    /// <summary>True when the process that wrote the file still runs. A stale file is left by an editor that crashed.</summary>
    public bool ProcessRuns()
    {
        try
        {
            using var process = Process.GetProcessById(Pid);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}

public sealed class UnrealLinkException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record UnrealStatus(int Protocol, string? PluginVersion, string? EngineVersion, string? Project, int Queued, bool Busy);

/// <summary>The plugin's answer to an import. Status is imported or failed.</summary>
public sealed record UnrealImportResult
{
    public string Status { get; init; } = "";
    public int? Job { get; init; }
    public string? Hero { get; init; }

    /// <summary>The content folder the assets are in, e.g. /Game/DeadlockTools/Haze.</summary>
    public string? Folder { get; init; }
    public string? SkeletalMesh { get; init; }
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
        $"{(Updated ? "Updated" : "Imported")} {Hero} in {Folder}: 1 skeletal mesh, {Animations} animation{(Animations == 1 ? "" : "s")}, " +
        $"{Materials} material{(Materials == 1 ? "" : "s")}, {Textures} texture{(Textures == 1 ? "" : "s")}";
}

/// <summary>Talks to the plugin's listener on 127.0.0.1. The plugin imports on the editor's game thread.</summary>
public sealed class UnrealLink
{
    /// <summary>The content folder heroes go under unless another is given.</summary>
    public const string DefaultDestination = "/Game/DeadlockTools";

    /// <summary>How long one request waits for Unreal before the client polls the job instead.</summary>
    public static readonly TimeSpan ServerWait = TimeSpan.FromSeconds(30);

    /// <summary>How long a send waits in all: a first import also compiles the hero's shaders.</summary>
    public static readonly TimeSpan ImportTimeout = TimeSpan.FromMinutes(20);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RequestTimeout = ServerWait + TimeSpan.FromSeconds(30);

    private readonly HttpClient http;
    private readonly UnrealConnection connection;

    public UnrealLink(HttpClient http, UnrealConnection connection)
    {
        this.http = http;
        this.connection = connection;
    }

    public UnrealConnection Connection => connection;

    public async Task<UnrealStatus> StatusAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/v1/status", null, ct).ConfigureAwait(false);
        await ThrowOnRefusalAsync(response, ct).ConfigureAwait(false);
        return await ReadAsync<UnrealStatus>(response, ct).ConfigureAwait(false);
    }

    /// <summary>Sends a package's manifest.json and waits until Unreal has imported it, or answered why not.</summary>
    /// <param name="destination">A content folder under /Game; null for <see cref="DefaultDestination"/>.</param>
    public async Task<UnrealImportResult> ImportAsync(string manifestPath, string? destination, IProgress<string>? progress, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["manifest"] = Path.GetFullPath(manifestPath),
            ["destination"] = destination is { Length: > 0 } ? destination : DefaultDestination,
            ["wait"] = ServerWait.TotalSeconds,
        };

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(ImportTimeout);

        UnrealImportResult result;
        using (var response = await SendAsync(HttpMethod.Post, "/v1/import", body, deadline.Token).ConfigureAwait(false))
        {
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                // The plugin checked the manifest or the destination and said what is wrong with it.
                return await ReadAsync<UnrealImportResult>(response, ct).ConfigureAwait(false) with { Status = "failed" };
            }

            await ThrowOnRefusalAsync(response, ct).ConfigureAwait(false);
            result = await ReadAsync<UnrealImportResult>(response, ct).ConfigureAwait(false);
        }

        while (result.Status is "queued" or "running")
        {
            progress?.Report(result.Status == "queued" ? "Waiting for Unreal Engine" : "Unreal Engine is importing");
            try
            {
                await Task.Delay(PollInterval, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new UnrealLinkException($"Unreal Engine did not finish the import within {ImportTimeout.TotalMinutes:0} minutes.");
            }

            using var response = await SendAsync(HttpMethod.Get, $"/v1/jobs/{result.Job}", null, deadline.Token).ConfigureAwait(false);
            await ThrowOnRefusalAsync(response, ct).ConfigureAwait(false);
            result = await ReadAsync<UnrealImportResult>(response, ct).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri($"http://127.0.0.1:{connection.Port}{path}"));
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", connection.Token);
        if (body is not null)
        {
            // A sized body: JsonContent streams it chunked, and the listener requires Content-Length.
            request.Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            return await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            var hint = connection.ProcessRuns()
                ? "The editor may be busy or its plugin stopped: look at its Output Log."
                : $"The connection file is from editor process {connection.Pid}, which is no longer running. Open the project again.";
            throw new UnrealLinkException($"Unreal Engine is not answering on 127.0.0.1:{connection.Port}. {hint}", e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new UnrealLinkException($"Unreal Engine did not answer within {RequestTimeout.TotalSeconds:0} s.", e);
        }
    }

    private static async Task ThrowOnRefusalAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var reason = "";
        try
        {
            var error = await response.Content.ReadFromJsonAsync<Dictionary<string, JsonElement>>(ct).ConfigureAwait(false);
            if (error is not null && error.TryGetValue("error", out var text) && text.ValueKind == JsonValueKind.String)
            {
                reason = text.GetString() ?? "";
            }
        }
        catch (JsonException)
        {
        }

        throw new UnrealLinkException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Unreal Engine refused the token. The connection file may be from another editor; open the project again.",
            HttpStatusCode.ServiceUnavailable => $"Unreal Engine is busy: {reason}",
            _ => $"Unreal Engine answered {(int)response.StatusCode}: {reason}",
        });
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(UnrealConnection.JsonOptions, ct).ConfigureAwait(false)
                ?? throw new UnrealLinkException("Unreal Engine sent an empty answer.");
        }
        catch (JsonException e)
        {
            throw new UnrealLinkException($"Unreal Engine's answer is not what this app expects: {e.Message}", e);
        }
    }
}
