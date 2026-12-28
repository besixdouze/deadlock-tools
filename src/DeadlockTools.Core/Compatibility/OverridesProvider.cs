namespace DeadlockTools.Core.Compatibility;

/// <summary>Which overrides file the app is using and why.</summary>
/// <param name="Source">"downloaded", "last good copy" or "bundled".</param>
/// <param name="Notes">Plain-language lines for detect, the diagnostics screen and logs.</param>
public sealed record OverridesChoice(OverridesFile? File, string Source, IReadOnlyList<string> Notes);

/// <summary>
/// Finds the best overrides.json: the newest copy from the configured URL when it downloads and validates, else the
/// last good copy saved in the data folder, else the copy bundled with the app. The highest valid revision wins;
/// a bad download never replaces a good file. HTTPS only.
/// </summary>
public sealed class OverridesProvider(HttpClient http, string? url, string cacheFolder, string bundledPath)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public string CachePath => Path.Combine(cacheFolder, "overrides.json");

    /// <summary>The URL from DEADLOCK_TOOLS_OVERRIDES_URL, else the one built into the app (may be empty).</summary>
    public static string? ConfiguredUrl =>
        Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_OVERRIDES_URL") is { Length: > 0 } fromEnvironment
            ? fromEnvironment
            : Branding.OverridesUrl is { Length: > 0 } built ? built : null;

    public async Task<OverridesChoice> LoadAsync(bool allowDownload, CancellationToken ct)
    {
        var notes = new List<string>();
        var candidates = new List<(OverridesFile File, string Source, int Preference)>();

        if (TryLoad(bundledPath, "bundled", notes) is { } bundled)
        {
            candidates.Add((bundled, "bundled", 0));
        }

        if (TryLoad(CachePath, "last good copy", notes) is { } cached)
        {
            candidates.Add((cached, "last good copy", 1));
        }

        if (!allowDownload)
        {
            notes.Add("Overrides download skipped (offline).");
        }
        else if (url is null)
        {
            notes.Add("No overrides URL is configured, so no newer corrections were looked for.");
        }
        else if (await DownloadAsync(url, notes, ct) is { } downloaded)
        {
            candidates.Add((downloaded, "downloaded", 2));
        }

        if (candidates.Count == 0)
        {
            notes.Add("No valid overrides.json was found; the tested build is unknown and no corrections apply.");
            return new OverridesChoice(null, "none", notes);
        }

        var best = candidates.OrderByDescending(static c => c.File.Revision).ThenByDescending(static c => c.Preference).First();
        notes.Add($"Using the {best.Source} overrides (revision {best.File.Revision}, tested build {best.File.LastTestedBuild}, {best.File.Heroes.Count} hero corrections).");
        return new OverridesChoice(best.File, best.Source, notes);
    }

    private async Task<OverridesFile?> DownloadAsync(string address, List<string> notes, CancellationToken ct)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            notes.Add($"The overrides URL {address} is not an https address; it was not used.");
            return null;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                notes.Add($"Overrides download failed: {(int)response.StatusCode} {response.ReasonPhrase}.");
                return null;
            }

            if (response.Content.Headers.ContentLength > OverridesFile.MaxBytes)
            {
                notes.Add("Overrides download refused: the file is too large.");
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var reader = new StreamReader(stream);
            var buffer = new char[OverridesFile.MaxBytes + 1];
            var read = await reader.ReadBlockAsync(buffer, timeout.Token);
            var json = new string(buffer, 0, read);

            var file = OverridesFile.Parse(json);
            SaveLastGood(json, notes);
            notes.Add($"Downloaded overrides revision {file.Revision} from {uri.Host}.");
            return file;
        }
        catch (InvalidDataException e)
        {
            notes.Add($"The downloaded overrides were rejected: {e.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            notes.Add($"Overrides download timed out after {Timeout.TotalSeconds:0} s.");
        }
        catch (HttpRequestException e)
        {
            notes.Add($"Overrides download failed: {e.Message}");
        }

        return null;
    }

    /// <summary>
    /// Written to a temporary file first, so a crash never leaves half a file as the last good copy. The app and the
    /// command line may do this at the same moment: each has its own temporary file, and one that loses goes on without.
    /// </summary>
    private void SaveLastGood(string json, List<string> notes)
    {
        var temp = $"{CachePath}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(cacheFolder);
            try
            {
                File.WriteAllText(temp, json);
                File.Move(temp, CachePath, overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            notes.Add($"The downloaded overrides are used now, but no copy was kept: {e.Message}");
        }
    }

    private static OverridesFile? TryLoad(string path, string what, List<string> notes)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return OverridesFile.Load(path);
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            notes.Add($"The {what} overrides at {path} were ignored: {e.Message}");
            return null;
        }
    }
}
