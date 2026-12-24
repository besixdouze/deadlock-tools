using DeadlockTools.Core;
using DeadlockTools.Core.Unity;

namespace DeadlockTools.Cli;

/// <summary>send --to unity, unity status and unity install: the commands that talk to Unity.</summary>
internal static class UnityCommand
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
            var link = new UnityLink(http, UnityConnection.Read(options.Value("--connection") ?? UnityConnection.DefaultPath));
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
                Console.Error.WriteLine($"Unity did not import the package: {result.Error ?? result.Status}");
                return ExitCodes.Failed;
            }

            Console.WriteLine($"Sent to {where}.");
            Console.WriteLine($"{result.Describe()}, {result.Seconds:0.0} s.");
            Console.WriteLine($"Prefab: {result.Prefab}, materials for the {result.RenderPipeline}");
            foreach (var warning in result.Warnings.Where(w => shown is null || !shown.Contains(w)))
            {
                Console.WriteLine($"Warning: {warning}");
            }

            return ExitCodes.Ok;
        }
        catch (UnityLinkException e)
        {
            Console.Error.WriteLine(e.Message);
            return ExitCodes.Failed;
        }
    }

    public static int Unity(CliArgs options)
    {
        var action = options.Positional.FirstOrDefault()?.ToLowerInvariant();
        return action switch
        {
            "status" => Status(options),
            "install" => Install(options),
            _ => throw new UsageException("unity needs status or install, e.g. unity install C:\\Projects\\MyGame"),
        };
    }

    private static string Describe(UnityConnection connection) =>
        $"Unity {connection.EngineVersion}, project {connection.Project} (package {connection.PluginVersion}) on 127.0.0.1:{connection.Port}";

    private static int Status(CliArgs options)
    {
        var path = options.Value("--connection") ?? UnityConnection.DefaultPath;
        try
        {
            var connection = UnityConnection.Read(path);
            Console.WriteLine($"Connection file: {path}");
            Console.WriteLine($"Written by:      Unity {connection.EngineVersion}, package {connection.PluginVersion}, process {connection.Pid}, {connection.StartedUtc}");
            Console.WriteLine($"Project:         {connection.ProjectFile}");
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var status = new UnityLink(http, connection).StatusAsync(CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine($"Listening:       127.0.0.1:{connection.Port}, protocol {status.Protocol}, {status.Queued} imports queued{(status.Busy ? ", importing now" : "")}.");
            return ExitCodes.Ok;
        }
        catch (UnityLinkException e)
        {
            Console.Error.WriteLine(e.Message);
            return ExitCodes.Failed;
        }
    }

    /// <summary>Copies the package into a project's Packages folder.</summary>
    private static int Install(CliArgs options)
    {
        var project = options.Positional.Skip(1).FirstOrDefault()
            ?? throw new UsageException("unity install needs the project's folder, e.g. unity install C:\\Projects\\MyGame");
        var source = UnityPackageInstaller.FindPackageSource()
            ?? throw new FileNotFoundException($"unity/{UnityPackageInstaller.PackageName} was not found next to the executable or in this folder's parents.");
        var result = UnityPackageInstaller.Install(Path.GetFullPath(project), source);
        if (!result.Installed)
        {
            Console.Error.WriteLine(result.Message);
            return ExitCodes.Failed;
        }

        Console.WriteLine(result.Message);
        Console.WriteLine($"The package then listens for {Branding.ExeName} send --to unity. Tested with Unity {UnityPackageInstaller.TestedEditors}.");
        return ExitCodes.Ok;
    }
}
