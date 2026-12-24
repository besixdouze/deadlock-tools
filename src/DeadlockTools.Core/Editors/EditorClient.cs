using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeadlockTools.Core.Editors;

/// <summary>What every connection file holds: where the editor's listener is and the token each request must carry.</summary>
internal interface IEditorConnection
{
    int Protocol { get; }
    int Port { get; }
    string Token { get; }
    int Pid { get; }
}

/// <summary>What every answer to an import holds. Status is queued, running, imported or failed.</summary>
internal interface IEditorImportResult
{
    string Status { get; }
    int? Job { get; }
}

/// <summary>How one editor is spoken of in messages, and the exception its problems are thrown as.</summary>
/// <param name="Program">The editor's name, e.g. "Unity".</param>
/// <param name="Part">What of ours runs in it: "plugin" or "package".</param>
/// <param name="Log">Where the editor writes its messages.</param>
internal sealed record EditorWords(string Program, string Part, string Log, Func<string, Exception?, Exception> Problem);

/// <summary>
/// The app's side of protocol 1 with an editor's listener on 127.0.0.1, which the Unreal plugin and the Unity package
/// both speak: GET /v1/status, POST /v1/import, GET /v1/jobs/{n}, every request with the token from the connection file.
/// </summary>
internal sealed class EditorClient(HttpClient http, IEditorConnection connection, EditorWords words)
{
    public const int SupportedProtocol = 1;

    /// <summary>How long one request waits for the editor before the client polls the job instead.</summary>
    public static readonly TimeSpan ServerWait = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RequestTimeout = ServerWait + TimeSpan.FromSeconds(30);

    internal static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.Strict,
    };

    /// <summary>Reads a connection file, or throws with a plain reason.</summary>
    /// <param name="notListening">What to say when there is no file: how to get the listener running.</param>
    public static T ReadConnection<T>(string path, EditorWords words, string notListening)
        where T : class, IEditorConnection
    {
        if (!File.Exists(path))
        {
            throw words.Problem($"{words.Program} is not listening: there is no connection file at {path}. {notListening}", null);
        }

        T? connection;
        try
        {
            connection = JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException e)
        {
            throw words.Problem($"The connection file {path} is not valid: {e.Message}", null);
        }

        if (connection is null || connection.Port is <= 0 or > 65535 || string.IsNullOrEmpty(connection.Token))
        {
            throw words.Problem($"The connection file {path} has no port or token.", null);
        }

        return connection.Protocol == SupportedProtocol
            ? connection
            : throw words.Problem(
                $"The {words.Program} {words.Part} speaks protocol {connection.Protocol}; this app speaks {SupportedProtocol}. " +
                $"Install the {words.Part} that comes with this app.", null);
    }

    /// <summary>True when the process that wrote the file still runs. A stale file is left by an editor that crashed.</summary>
    public static bool ProcessRuns(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    public async Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null, ct).ConfigureAwait(false);
        await ThrowOnRefusalAsync(response, ct).ConfigureAwait(false);
        return await ReadAsync<T>(response, ct).ConfigureAwait(false);
    }

    /// <summary>Sends a package's manifest.json and waits until the editor has imported it, or answered why not.</summary>
    /// <param name="timeout">How long to wait in all.</param>
    public async Task<T> ImportAsync<T>(string manifestPath, string destination, TimeSpan timeout, IProgress<string>? progress, CancellationToken ct)
        where T : class, IEditorImportResult
    {
        var body = new Dictionary<string, object>
        {
            ["manifest"] = Path.GetFullPath(manifestPath),
            ["destination"] = destination,
            ["wait"] = ServerWait.TotalSeconds,
        };

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);

        T result;
        using (var response = await SendAsync(HttpMethod.Post, "/v1/import", body, deadline.Token).ConfigureAwait(false))
        {
            // Refused: the listener checked the manifest or the destination and says what is wrong with it.
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                return await ReadAsync<T>(response, ct).ConfigureAwait(false);
            }

            await ThrowOnRefusalAsync(response, ct).ConfigureAwait(false);
            result = await ReadAsync<T>(response, ct).ConfigureAwait(false);
        }

        while (result.Status is "queued" or "running")
        {
            progress?.Report(result.Status == "queued" ? $"Waiting for {words.Program}" : $"{words.Program} is importing");
            try
            {
                await Task.Delay(PollInterval, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw words.Problem($"{words.Program} did not finish the import within {timeout.TotalMinutes:0} minutes.", null);
            }

            result = await GetAsync<T>($"/v1/jobs/{result.Job}", deadline.Token).ConfigureAwait(false);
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
            var hint = ProcessRuns(connection.Pid)
                ? $"The editor may be busy or its {words.Part} stopped: look at its {words.Log}."
                : $"The connection file is from editor process {connection.Pid}, which is no longer running. Open the project again.";
            throw words.Problem($"{words.Program} is not answering on 127.0.0.1:{connection.Port}. {hint}", e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw words.Problem($"{words.Program} did not answer within {RequestTimeout.TotalSeconds:0} s.", e);
        }
    }

    private async Task ThrowOnRefusalAsync(HttpResponseMessage response, CancellationToken ct)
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

        throw words.Problem(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => $"{words.Program} refused the token. The connection file may be from another editor; open the project again.",
            HttpStatusCode.ServiceUnavailable => $"{words.Program} is busy: {reason}",
            _ => $"{words.Program} answered {(int)response.StatusCode}: {reason}",
        }, null);
    }

    private async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct).ConfigureAwait(false)
                ?? throw words.Problem($"{words.Program} sent an empty answer.", null);
        }
        catch (JsonException e)
        {
            throw words.Problem($"{words.Program}'s answer is not what this app expects: {e.Message}", e);
        }
    }
}
