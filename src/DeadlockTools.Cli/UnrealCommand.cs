using DeadlockTools.Core;
using DeadlockTools.Core.Unreal;

namespace DeadlockTools.Cli;

/// <summary>send --to unreal, unreal status and unreal install: the commands that talk to Unreal Engine.</summary>
internal static class UnrealCommand
{
    /// <summary>
    /// Sends one package to the editor that wrote the connection file and prints its answer, leaving out warnings
    /// already printed (the export's own).
    /// </summary>
    public static int SendManifest(string manifest, CliArgs options, IReadOnlyCollection<string>? shown = null)
    {
        try
        {
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var link = new UnrealLink(http, UnrealConnection.Read(options.Value("--connection") ?? UnrealConnection.DefaultPath));
            var where = Describe(link.Connection);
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
            var result = link.ImportAsync(manifest, options.Value("--destination"), progress, CancellationToken.None).GetAwaiter().GetResult();
            if (!result.Imported)
            {
                Console.Error.WriteLine($"Unreal Engine did not import the package: {result.Error ?? result.Status}");
                return ExitCodes.Failed;
            }

            Console.WriteLine($"Sent to {where}.");
            Console.WriteLine($"{result.Describe()}, {result.Seconds:0.0} s.");
            Console.WriteLine(result.StaticMesh is null ? $"Skeletal mesh: {result.SkeletalMesh}" : $"Static mesh: {result.StaticMesh}");
            foreach (var warning in result.Warnings.Where(w => shown is null || !shown.Contains(w)))
            {
                Console.WriteLine($"Warning: {warning}");
            }

            return result.Warnings.Count > 0 ? ExitCodes.Warnings : ExitCodes.Ok;
        }
        catch (UnrealLinkException e)
        {
            Console.Error.WriteLine(e.Message);
            return ExitCodes.Failed;
        }
    }

    public static int Unreal(CliArgs options)
    {
        var action = options.Positional.FirstOrDefault()?.ToLowerInvariant();
        return action switch
        {
            "status" => Status(options),
            "install" => Install(options),
            _ => throw new UsageException("unreal needs status or install, e.g. unreal install C:\\Projects\\MyGame\\MyGame.uproject"),
        };
    }

    private static string Describe(UnrealConnection connection) =>
        $"Unreal Engine {connection.EngineVersion}, project {connection.Project} (plugin {connection.PluginVersion}) on 127.0.0.1:{connection.Port}";

    private static int Status(CliArgs options)
    {
        var path = options.Value("--connection") ?? UnrealConnection.DefaultPath;
        try
        {
            var connection = UnrealConnection.Read(path);
            Console.WriteLine($"Connection file: {path}");
            Console.WriteLine($"Written by:      Unreal Engine {connection.EngineVersion}, plugin {connection.PluginVersion}, process {connection.Pid}, {connection.StartedUtc}");
            Console.WriteLine($"Project:         {connection.ProjectFile}");
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var status = new UnrealLink(http, connection).StatusAsync(CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine($"Listening:       127.0.0.1:{connection.Port}, protocol {status.Protocol}, {status.Queued} imports queued{(status.Busy ? ", importing now" : "")}.");
            return ExitCodes.Ok;
        }
        catch (UnrealLinkException e)
        {
            Console.Error.WriteLine(e.Message);
            return ExitCodes.Failed;
        }
    }

    /// <summary>Copies the plugin into a project's Plugins folder.</summary>
    private static int Install(CliArgs options)
    {
        var project = options.Positional.Skip(1).FirstOrDefault()
            ?? throw new UsageException("unreal install needs the project's .uproject file, e.g. unreal install C:\\Projects\\MyGame\\MyGame.uproject");
        var source = UnrealPluginInstaller.FindPluginSource()
            ?? throw new FileNotFoundException($"unreal/{UnrealPluginInstaller.PluginName} was not found next to the executable or in this folder's parents.");
        var result = UnrealPluginInstaller.Install(Path.GetFullPath(project), source);
        if (!result.Installed)
        {
            Console.Error.WriteLine(result.Message);
            return ExitCodes.Failed;
        }

        Console.WriteLine(result.Message);
        Console.WriteLine($"The plugin then listens for {Branding.ExeName} send --to unreal. Tested with Unreal Engine {UnrealPluginInstaller.TestedEngine}.");
        return ExitCodes.Ok;
    }
}
