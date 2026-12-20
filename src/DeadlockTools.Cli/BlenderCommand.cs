using System.Diagnostics;
using DeadlockTools.Core;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Export;

namespace DeadlockTools.Cli;

/// <summary>send, blender status and blender install: the commands that talk to Blender rather than the game.</summary>
internal static class BlenderCommand
{
    public const string AddonFolderName = "deadlock_tools_blender";

    public static int Send(CliArgs options)
    {
        var target = options.Positional.FirstOrDefault()
            ?? throw new UsageException("send needs a package folder or its manifest.json, e.g. send exports/Haze_6916");
        var manifest = Directory.Exists(target) ? Path.Combine(target, PackageManifest.FileName) : target;
        if (!File.Exists(manifest))
        {
            Console.Error.WriteLine($"No {PackageManifest.FileName} at {Path.GetFullPath(manifest)}.");
            return ExitCodes.Failed;
        }

        return SendManifest(manifest, options);
    }

    /// <summary>
    /// Sends one package to the Blender that wrote the connection file and prints Blender's answer, leaving out
    /// warnings already printed (the export's own).
    /// </summary>
    public static int SendManifest(string manifest, CliArgs options, IReadOnlyCollection<string>? shown = null)
    {
        var frameRate = ParseFrameRate(options.Value("--fps"));
        try
        {
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var link = new BlenderLink(http, BlenderConnection.Read(options.Value("--connection") ?? BlenderConnection.DefaultPath));
            var where = $"Blender {link.Connection.BlenderVersion} (add-on {link.Connection.AddonVersion}) on 127.0.0.1:{link.Connection.Port}";
            Console.Error.WriteLine($"  Sending {Path.GetFullPath(manifest)} to {where}");

            var last = "";
            var progress = new Commands.SyncProgress<string>(step =>
            {
                if (step != last)
                {
                    Console.Error.WriteLine($"  {step} ...");
                    last = step;
                }
            });
            var result = link.ImportAsync(manifest, frameRate, progress, CancellationToken.None).GetAwaiter().GetResult();
            return Print(result, where, shown ?? []);
        }
        catch (BlenderLinkException e)
        {
            Console.Error.WriteLine(e.Message);
            return ExitCodes.Failed;
        }
    }

    private static int Print(BlenderImportResult result, string where, IReadOnlyCollection<string> shown)
    {
        if (result.NeedsAnswer)
        {
            Console.WriteLine($"Blender is asking before it imports: {result.Error}");
            Console.WriteLine("Answer in Blender's dialog or the add-on panel, or send again with --fps keep or --fps switch.");
            return ExitCodes.Warnings;
        }

        if (!result.Imported)
        {
            Console.Error.WriteLine($"Blender did not import the package: {result.Error ?? result.Status}");
            return ExitCodes.Failed;
        }

        var range = result.FrameRange is { Length: 2 } r ? $"frames {r[0]} to {r[1]}" : "no frame range";
        Console.WriteLine($"Sent to {where}.");
        Console.WriteLine($"Imported {result.Hero} into collection \"{result.Collection}\": {result.Objects} objects, {result.Actions} clips, {result.Seconds:0.0} s.");
        Console.WriteLine(result.StartAction is null
            ? "No start clip: nothing is playing."
            : $"Playing \"{result.StartAction}\" ({range} at {result.Fps:0.###} fps).");
        foreach (var warning in result.Warnings.Where(w => !shown.Contains(w)))
        {
            Console.WriteLine($"Warning: {warning}");
        }

        return ExitCodes.Ok;
    }

    public static int Blender(CliArgs options)
    {
        var action = options.Positional.FirstOrDefault()?.ToLowerInvariant();
        return action switch
        {
            "status" => Status(options),
            "install" => Install(options),
            _ => throw new UsageException("blender needs status or install, e.g. blender status"),
        };
    }

    private static int Status(CliArgs options)
    {
        var path = options.Value("--connection") ?? BlenderConnection.DefaultPath;
        try
        {
            var connection = BlenderConnection.Read(path);
            Console.WriteLine($"Connection file: {path}");
            Console.WriteLine($"Written by:      Blender {connection.BlenderVersion}, add-on {connection.AddonVersion}, process {connection.Pid}, {connection.StartedUtc}");
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var status = new BlenderLink(http, connection).StatusAsync(CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine($"Listening:       127.0.0.1:{connection.Port}, protocol {status.Protocol}, {status.Queued} imports queued.");
            return ExitCodes.Ok;
        }
        catch (BlenderLinkException e)
        {
            Console.Error.WriteLine(e.Message);
            return ExitCodes.Failed;
        }
    }

    /// <summary>Builds the add-on with Blender's own extension tool and installs it into Blender's user repository.</summary>
    private static int Install(CliArgs options)
    {
        var blender = FindBlender(options.Value("--blender"));
        var source = FindAddonSource();
        var build = Path.Combine(Path.GetTempPath(), $"{Branding.DataFolderName}-addon-{Environment.ProcessId}");
        Directory.CreateDirectory(build);
        try
        {
            Console.Error.WriteLine($"  Building the add-on from {source}");
            var (code, output) = Run(blender, ["--background", "--factory-startup", "--command", "extension", "build",
                "--source-dir", source, "--output-dir", build]);
            var zip = Directory.EnumerateFiles(build, "*.zip").SingleOrDefault();
            if (code != 0 || zip is null)
            {
                Console.Error.WriteLine(output);
                Console.Error.WriteLine($"Blender could not build the add-on (exit {code}).");
                return ExitCodes.Failed;
            }

            // Not --factory-startup: installing and enabling updates the user's own preferences.
            Console.Error.WriteLine($"  Installing {Path.GetFileName(zip)} into {blender}");
            (code, output) = Run(blender, ["--command", "extension", "install-file", "--repo", "user_default", "--enable", zip]);
            Console.WriteLine(output.Trim());
            if (code != 0)
            {
                Console.Error.WriteLine($"Blender could not install the add-on (exit {code}).");
                return ExitCodes.Failed;
            }

            Console.WriteLine($"Installed and enabled {Path.GetFileName(zip)}. Restart Blender if it is open; the add-on then listens for {Branding.ExeName} send.");
            return ExitCodes.Ok;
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

    private static (int Code, string Output) Run(string exe, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {exe}.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout + stderr.GetAwaiter().GetResult());
    }

    /// <summary>--blender, DEADLOCK_TOOLS_BLENDER, else the newest Blender in Program Files.</summary>
    internal static string FindBlender(string? given)
    {
        var path = given ?? Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_BLENDER");
        if (path is not null)
        {
            return File.Exists(path) ? path : throw new UsageException($"No Blender at {path}.");
        }

        var foundation = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation");
        var newest = Directory.Exists(foundation)
            ? Directory.EnumerateDirectories(foundation)
                .Select(static d => (Folder: d, Version: Version.TryParse(Path.GetFileName(d).Replace("Blender", "").Trim(), out var v) ? v : null))
                .Where(static x => x.Version is not null && x.Version >= new Version(5, 2) && File.Exists(Path.Combine(x.Folder, "blender.exe")))
                .OrderByDescending(static x => x.Version)
                .Select(static x => Path.Combine(x.Folder, "blender.exe"))
                .FirstOrDefault()
            : null;
        return newest ?? throw new UsageException($"No Blender 5.2 or newer found in {foundation}. Pass --blender <blender.exe>.");
    }

    /// <summary>blender/deadlock_tools_blender next to the executable, else in the repository the command runs from.</summary>
    private static string FindAddonSource()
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

        throw new FileNotFoundException($"blender/{AddonFolderName} was not found next to the executable or in this folder's parents.");
    }

    private static FrameRateChoice ParseFrameRate(string? value) => value?.ToLowerInvariant() switch
    {
        null or "ask" => FrameRateChoice.Ask,
        "keep" => FrameRateChoice.Keep,
        "switch" => FrameRateChoice.Switch,
        _ => throw new UsageException("--fps takes ask, keep or switch."),
    };
}
