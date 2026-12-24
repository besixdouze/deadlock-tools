using DeadlockTools.Core;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Export;

namespace DeadlockTools.Cli;

/// <summary>send, blender status and blender install: the commands that talk to Blender rather than the game.</summary>
/// <remarks>send --to unreal and the unreal commands are in <see cref="UnrealCommand"/>, Unity's in <see cref="UnityCommand"/>.</remarks>
internal static class BlenderCommand
{
    public const string AddonFolderName = AddonInstaller.AddonFolderName;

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

        return SendTo(manifest, options);
    }

    /// <summary>--to blender (the default), --to unreal or --to unity.</summary>
    public static int SendTo(string manifest, CliArgs options, IReadOnlyCollection<string>? shown = null) => options.Value("--to")?.ToLowerInvariant() switch
    {
        null or "blender" => SendManifest(manifest, options, shown),
        "unreal" => UnrealCommand.SendManifest(manifest, options, shown),
        "unity" => UnityCommand.SendManifest(manifest, options, shown),
        _ => throw new UsageException("--to takes blender, unreal or unity."),
    };

    /// <summary>
    /// Sends one package to the Blender that wrote the connection file and prints Blender's answer, leaving out
    /// warnings already printed (the export's own).
    /// </summary>
    public static int SendManifest(string manifest, CliArgs options, IReadOnlyCollection<string>? shown = null)
    {
        var import = new BlenderImportOptions(ParseFrameRate(options.Value("--fps")), ParseBones(options.Value("--bones")),
            options.Has("--at-cursor"), FitTimeline: !options.Has("--keep-timeline"));
        try
        {
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var link = new BlenderLink(http, BlenderConnection.Read(options.Value("--connection") ?? BlenderConnection.DefaultPath));
            var where = $"Blender {link.Connection.BlenderVersion} (add-on {link.Connection.AddonVersion}) on 127.0.0.1:{link.Connection.Port}";
            Console.Error.WriteLine($"  Sending {Path.GetFullPath(manifest)} to {where}");
            if (import.NeedsNewerAddon(link.Connection.AddonVersion))
            {
                Console.Error.WriteLine($"  Add-on {link.Connection.AddonVersion} does not know --bones, --at-cursor or --keep-timeline and leaves them out. Update it: {Branding.ExeName} blender install");
            }

            var last = "";
            var progress = new Commands.SyncProgress<string>(step =>
            {
                if (step != last)
                {
                    Console.Error.WriteLine($"  {step} ...");
                    last = step;
                }
            });
            var result = link.ImportAsync(manifest, import, progress, CancellationToken.None).GetAwaiter().GetResult();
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
        Console.WriteLine($"Imported {result.Hero} into collection \"{result.Collection}\": {result.Describe()}, {result.Seconds:0.0} s.");
        if (result.Actions > 0)
        {
            Console.WriteLine(result.StartAction is null
                ? "No start clip: nothing is playing."
                : $"Playing \"{result.StartAction}\" ({range} at {result.Fps:0.###} fps).");
        }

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
        var source = AddonInstaller.FindAddonSource()
            ?? throw new FileNotFoundException($"blender/{AddonFolderName} was not found next to the executable or in this folder's parents.");
        var progress = new Commands.SyncProgress<string>(step => Console.Error.WriteLine($"  {step}"));
        var result = AddonInstaller.InstallAsync(blender, source, progress, CancellationToken.None).GetAwaiter().GetResult();
        if (!result.Installed)
        {
            Console.Error.WriteLine(result.Output);
            Console.Error.WriteLine(result.Message);
            return ExitCodes.Failed;
        }

        Console.WriteLine(result.Output.Trim());
        Console.WriteLine($"{result.Message} The add-on then listens for {Branding.ExeName} send.");
        return ExitCodes.Ok;
    }

    /// <summary>--blender, DEADLOCK_TOOLS_BLENDER, else the newest Blender in Program Files.</summary>
    internal static string FindBlender(string? given) =>
        AddonInstaller.FindBlender(given, out var problem) ?? throw new UsageException($"{problem} Pass --blender <blender.exe>.");

    private static FrameRateChoice ParseFrameRate(string? value) => value?.ToLowerInvariant() switch
    {
        null or "ask" => FrameRateChoice.Ask,
        "keep" => FrameRateChoice.Keep,
        "switch" => FrameRateChoice.Switch,
        _ => throw new UsageException("--fps takes ask, keep or switch."),
    };

    private static BoneDirection ParseBones(string? value) => value?.ToLowerInvariant() switch
    {
        null or "game" => BoneDirection.Game,
        "balanced" => BoneDirection.Balanced,
        "connected" => BoneDirection.Connected,
        _ => throw new UsageException("--bones takes game, balanced or connected."),
    };
}
