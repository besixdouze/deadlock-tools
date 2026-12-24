using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeadlockTools.Core.Export;

namespace DeadlockTools.Core.Blender;

/// <summary>What to do when Blender's scene already has animation at another frame rate.</summary>
public enum FrameRateChoice
{
    /// <summary>Blender asks the user, and the send reports that it is waiting for the answer.</summary>
    Ask,

    /// <summary>Keep the scene's rate; the clips are converted and their timing stays right.</summary>
    Keep,

    /// <summary>Switch the scene to the clips' rate.</summary>
    Switch,
}

/// <summary>
/// Which way Blender draws the bones. The motion is the same in all three: Blender's glTF importer turns the keys with
/// the bones. In the game's own directions a bone does not point at the next one, which is hard to pose by hand.
/// </summary>
public enum BoneDirection
{
    /// <summary>The game's own axes, unchanged. Best when the hero goes back to a game or another tool.</summary>
    Game,

    /// <summary>Each bone along whichever of its own axes is closest to its child.</summary>
    Balanced,

    /// <summary>Each bone points exactly at its child. The nicest to look at; its axes match the game's least.</summary>
    Connected,
}

/// <summary>What the user chose for an import, sent along with the package. An older add-on ignores what it does not know.</summary>
public sealed record BlenderImportOptions(
    FrameRateChoice FrameRate = FrameRateChoice.Ask,
    BoneDirection Bones = BoneDirection.Game,
    bool AtCursor = false,
    bool FitTimeline = true)
{
    /// <summary>The first add-on version that knows every option here.</summary>
    public static readonly Version NeedsAddon = new(0, 1, 1);

    private static readonly Version ReadsMaps = new(0, 1, 2);

    /// <summary>Whether an add-on of this version can read a map; an older one takes it for a hero without bones.</summary>
    public static bool KnowsMaps(string? addonVersion) => Version.TryParse(addonVersion, out var version) && version >= ReadsMaps;

    /// <summary>True when an option was chosen that an add-on of this version would leave out.</summary>
    public bool NeedsNewerAddon(string? addonVersion) =>
        (Bones != BoneDirection.Game || AtCursor || !FitTimeline) && (!Version.TryParse(addonVersion, out var version) || version < NeedsAddon);
}

/// <summary>
/// The connection file the Blender add-on's listener writes (%LOCALAPPDATA%\DeadlockTools\blender.json): the port on
/// 127.0.0.1 and the token every request must carry. Protocol 1 is described in the add-on's listener.py.
/// </summary>
public sealed record BlenderConnection(int Protocol, int Port, string Token, int Pid, string? AddonVersion, string? BlenderVersion, string? StartedUtc)
{
    public const string FileName = "blender.json";
    public const int SupportedProtocol = 1;

    public static string DefaultPath => Path.Combine(Branding.DataFolder, FileName);

    internal static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.Strict,
    };

    /// <summary>Reads the connection file. Throws <see cref="BlenderLinkException"/> with a plain reason.</summary>
    public static BlenderConnection Read(string path)
    {
        if (!File.Exists(path))
        {
            throw new BlenderLinkException(
                $"Blender is not listening: there is no connection file at {path}. Open Blender with the " +
                $"{Branding.ProductName} add-on enabled ({Branding.ExeName} blender install).");
        }

        BlenderConnection? connection;
        try
        {
            connection = JsonSerializer.Deserialize<BlenderConnection>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException e)
        {
            throw new BlenderLinkException($"The connection file {path} is not valid: {e.Message}");
        }

        if (connection is null || connection.Port is <= 0 or > 65535 || string.IsNullOrEmpty(connection.Token))
        {
            throw new BlenderLinkException($"The connection file {path} has no port or token.");
        }

        if (connection.Protocol != SupportedProtocol)
        {
            throw new BlenderLinkException(
                $"The Blender add-on speaks protocol {connection.Protocol}; this app speaks {SupportedProtocol}. " +
                "Install the add-on that comes with this app.");
        }

        return connection;
    }

    /// <summary>True when the process that wrote the file still runs. A stale file is left by a Blender that crashed.</summary>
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

public sealed class BlenderLinkException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record BlenderStatus(int Protocol, string? AddonVersion, string? BlenderVersion, int Queued);

/// <summary>The add-on's answer to an import. Status is imported, needs_answer or failed.</summary>
public sealed record BlenderImportResult
{
    public string Status { get; init; } = "";
    public int? Job { get; init; }
    public string? Hero { get; init; }
    public string? Collection { get; init; }
    public string? Rig { get; init; }
    public int Objects { get; init; }
    public int Actions { get; init; }
    public string? StartAction { get; init; }
    public int[]? FrameRange { get; init; }
    public double? Fps { get; init; }
    public double? SceneFps { get; init; }
    public double? ClipFps { get; init; }
    public double? Seconds { get; init; }
    public string? Error { get; init; }
    public List<string> Warnings { get; init; } = [];

    public bool Imported => Status == "imported";
    public bool NeedsAnswer => Status == "needs_answer";

    /// <summary>What arrived. Crates and maps have no clips to count.</summary>
    public string Describe() => Plural.Of(Objects, "object") + (Actions > 0 ? $", {Plural.Of(Actions, "clip")}" : "");
}

/// <summary>Talks to the add-on's listener on 127.0.0.1. The add-on imports on Blender's main thread.</summary>
public sealed class BlenderLink
{
    /// <summary>How long one request waits for Blender before the client polls the job instead.</summary>
    public static readonly TimeSpan ServerWait = TimeSpan.FromSeconds(30);

    /// <summary>How long a send waits in all, for a hero with hundreds of clips on a slow machine.</summary>
    public static readonly TimeSpan ImportTimeout = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RequestTimeout = ServerWait + TimeSpan.FromSeconds(30);

    private readonly HttpClient http;
    private readonly BlenderConnection connection;

    public BlenderLink(HttpClient http, BlenderConnection connection)
    {
        this.http = http;
        this.connection = connection;
    }

    public BlenderConnection Connection => connection;

    public async Task<BlenderStatus> StatusAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/v1/status", null, ct).ConfigureAwait(false);
        await ThrowOnRefusalAsync(response, ct).ConfigureAwait(false);
        return await ReadAsync<BlenderStatus>(response, ct).ConfigureAwait(false);
    }

    /// <summary>Sends a package's manifest.json and waits until Blender has imported it, or answered why not.</summary>
    public async Task<BlenderImportResult> ImportAsync(string manifestPath, BlenderImportOptions options, IProgress<string>? progress, CancellationToken ct)
    {
        if (!BlenderImportOptions.KnowsMaps(connection.AddonVersion) && IsMap(manifestPath))
        {
            throw new BlenderLinkException($"The add-on in Blender ({connection.AddonVersion}) cannot read maps. Install the one that comes with this app, then restart Blender.");
        }

        var body = new Dictionary<string, object>
        {
            ["manifest"] = Path.GetFullPath(manifestPath),
            ["frame_rate"] = options.FrameRate.ToString().ToLowerInvariant(),
            ["bones"] = options.Bones.ToString().ToLowerInvariant(),
            ["at_cursor"] = options.AtCursor,
            ["fit_timeline"] = options.FitTimeline,
            ["wait"] = ServerWait.TotalSeconds,
        };

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(ImportTimeout);

        BlenderImportResult result;
        using (var response = await SendAsync(HttpMethod.Post, "/v1/import", body, deadline.Token).ConfigureAwait(false))
        {
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                // The add-on checked the manifest and said what is wrong with it.
                return await ReadAsync<BlenderImportResult>(response, ct).ConfigureAwait(false) with { Status = "failed" };
            }

            await ThrowOnRefusalAsync(response, ct).ConfigureAwait(false);
            result = await ReadAsync<BlenderImportResult>(response, ct).ConfigureAwait(false);
        }

        while (result.Status is "queued" or "running")
        {
            progress?.Report(result.Status == "queued" ? "Waiting for Blender" : "Blender is importing");
            try
            {
                await Task.Delay(PollInterval, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new BlenderLinkException($"Blender did not finish the import within {ImportTimeout.TotalMinutes:0} minutes.");
            }

            using var response = await SendAsync(HttpMethod.Get, $"/v1/jobs/{result.Job}", null, deadline.Token).ConfigureAwait(false);
            await ThrowOnRefusalAsync(response, ct).ConfigureAwait(false);
            result = await ReadAsync<BlenderImportResult>(response, ct).ConfigureAwait(false);
        }

        return result;
    }

    private static bool IsMap(string manifestPath)
    {
        try
        {
            return PackageManifest.FromJson(File.ReadAllText(manifestPath)).Kind == AssetKind.Map;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return false; // the add-on reads it too, and says what is wrong
        }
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
                ? "Its listener may be stopped: start it in the add-on's panel."
                : $"The connection file is from Blender process {connection.Pid}, which is no longer running. Open Blender again.";
            throw new BlenderLinkException($"Blender is not answering on 127.0.0.1:{connection.Port}. {hint}", e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new BlenderLinkException($"Blender did not answer within {RequestTimeout.TotalSeconds:0} s.", e);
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

        throw new BlenderLinkException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Blender refused the token. The connection file may be from another Blender; restart its listener.",
            HttpStatusCode.ServiceUnavailable => $"Blender is busy: {reason}",
            _ => $"Blender answered {(int)response.StatusCode}: {reason}",
        });
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(BlenderConnection.JsonOptions, ct).ConfigureAwait(false)
                ?? throw new BlenderLinkException("Blender sent an empty answer.");
        }
        catch (JsonException e)
        {
            throw new BlenderLinkException($"Blender's answer is not what this app expects: {e.Message}", e);
        }
    }
}
