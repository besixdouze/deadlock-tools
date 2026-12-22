using System.Diagnostics;

namespace DeadlockTools.Core.Blender;

/// <param name="Output">What Blender printed, for the log and the error report.</param>
public sealed record AddonInstallResult(bool Installed, string Message, string Output);

/// <summary>
/// Builds the add-on with Blender's own extension tool and installs it into Blender's user repository. Used by
/// <c>blender install</c> and the app's first run and settings.
/// </summary>
public static class AddonInstaller
{
    public const string AddonFolderName = "deadlock_tools_blender";
    public static readonly Version MinimumBlender = new(5, 2);

    /// <summary>The given path, DEADLOCK_TOOLS_BLENDER, else the newest Blender 5.2 or later in Program Files.</summary>
    /// <returns>The path, or null with <paramref name="problem"/> saying why.</returns>
    public static string? FindBlender(string? given, out string? problem)
    {
        problem = null;
        var path = given is { Length: > 0 } ? given : Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_BLENDER");
        if (path is { Length: > 0 })
        {
            if (File.Exists(path))
            {
                return path;
            }

            problem = $"No Blender at {path}.";
            return null;
        }

        var foundation = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation");
        var newest = Directory.Exists(foundation)
            ? Directory.EnumerateDirectories(foundation)
                .Select(static d => (Folder: d, Version: Version.TryParse(Path.GetFileName(d).Replace("Blender", "").Trim(), out var v) ? v : null))
                .Where(static x => x.Version is not null && x.Version >= MinimumBlender && File.Exists(Path.Combine(x.Folder, "blender.exe")))
                .OrderByDescending(static x => x.Version)
                .Select(static x => Path.Combine(x.Folder, "blender.exe"))
                .FirstOrDefault()
            : null;
        if (newest is null)
        {
            problem = $"No Blender {MinimumBlender} or newer found in {foundation}.";
        }

        return newest;
    }

    /// <summary>blender/deadlock_tools_blender next to the executable, else in the parents of the current folder.</summary>
    public static string? FindAddonSource()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "blender", AddonFolderName);
        if (File.Exists(Path.Combine(beside, "blender_manifest.toml")))
        {
            return beside;
        }

        for (var folder = new DirectoryInfo(Environment.CurrentDirectory); folder is not null; folder = folder.Parent)
        {
            var candidate = Path.Combine(folder.FullName, "blender", AddonFolderName);
            if (File.Exists(Path.Combine(candidate, "blender_manifest.toml")))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>The version of the add-on that comes with this app, or null when its files are missing.</summary>
    public static Version? ShippedVersion()
    {
        if (FindAddonSource() is not { } source)
        {
            return null;
        }

        const string prefix = "version = \"";
        var line = File.ReadLines(Path.Combine(source, "blender_manifest.toml")).FirstOrDefault(static l => l.StartsWith(prefix, StringComparison.Ordinal));
        return Version.TryParse(line?[prefix.Length..].TrimEnd().TrimEnd('"'), out var version) ? version : null;
    }

    /// <summary>Builds the add-on from <paramref name="source"/> and installs and enables it in the user's Blender.</summary>
    public static async Task<AddonInstallResult> InstallAsync(string blender, string source, IProgress<string>? progress, CancellationToken ct)
    {
        var build = Path.Combine(Path.GetTempPath(), $"{Branding.DataFolderName}-addon-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(build);
        try
        {
            progress?.Report($"Building the add-on from {source}");
            var (code, output) = await RunAsync(blender, ["--background", "--factory-startup", "--command", "extension", "build",
                "--source-dir", source, "--output-dir", build], ct).ConfigureAwait(false);
            var zip = Directory.EnumerateFiles(build, "*.zip").SingleOrDefault();
            if (code != 0 || zip is null)
            {
                return new AddonInstallResult(false, $"Blender could not build the add-on (exit {code}).", output);
            }

            // Not --factory-startup: installing and enabling updates the user's own preferences.
            progress?.Report($"Installing {Path.GetFileName(zip)} into {blender}");
            var (installCode, installOutput) = await RunAsync(blender, ["--command", "extension", "install-file", "--repo", "user_default", "--enable", zip], ct)
                .ConfigureAwait(false);
            output += installOutput;
            return installCode == 0
                ? new AddonInstallResult(true, $"Installed and enabled {Path.GetFileName(zip)}. Restart Blender if it is open.", output)
                : new AddonInstallResult(false, $"Blender could not install the add-on (exit {installCode}).", output);
        }
        finally
        {
            try
            {
                Directory.Delete(build, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task<(int Code, string Output)> RunAsync(string exe, IEnumerable<string> args, CancellationToken ct)
    {
        var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {exe}.");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return (process.ExitCode, await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false));
    }
}
