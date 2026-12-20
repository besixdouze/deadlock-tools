using System.Diagnostics;
using System.Globalization;
using DeadlockTools.Cli;
using DeadlockTools.Core;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Game;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Vpk;
using Microsoft.Extensions.Logging;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

CliArgs options;
try
{
    options = CliArgs.Parse(args);
}
catch (UsageException e)
{
    Console.Error.WriteLine(e.Message);
    return ExitCodes.Usage;
}

if (options.Command is null or "help" or "--help" or "-h")
{
    Console.WriteLine(CliArgs.Usage);
    return options.Command is null ? ExitCodes.Usage : ExitCodes.Ok;
}

if (options.Command is "--version" or "version")
{
    Console.WriteLine($"{Branding.ProductName} {Branding.AppVersion} ({Branding.Disclaimer})");
    Console.WriteLine($"Parser: {ParserInfo.Description}");
    return ExitCodes.Ok;
}

using var loggerFactory = LoggerFactory.Create(builder =>
{
    // Logs go to stderr so command output stays clean for scripts.
    builder.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
    builder.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
    builder.AddFilter(level => level >= (options.Verbose ? LogLevel.Debug : LogLevel.Warning));
});
var logger = loggerFactory.CreateLogger("cli");

GameInstall? install = null;
try
{
    var locator = new SteamGameLocator();
    install = ResolveInstall(locator, options);
    var overrides = LoadOverrides(logger);

    switch (options.Command)
    {
        case "detect":
            return Commands.Detect(install, overrides);

        case "heroes":
        {
            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            return Commands.Heroes(new HeroCatalog(session, overrides), options.Has("--all"));
        }

        case "clips":
        {
            var hero = options.Positional.FirstOrDefault() ?? throw new UsageException("clips needs a hero, e.g. clips hero_haze");
            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            return Commands.Clips(new HeroCatalog(session, overrides), hero, options.Has("--unreferenced"));
        }

        case "export":
        {
            var hero = options.Positional.FirstOrDefault() ?? throw new UsageException("export needs a hero, e.g. export hero_haze --out exports");
            var output = options.Value("--out") ?? throw new UsageException("export needs --out <folder>");
            var clips = (options.Value("--clips") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            var catalog = new HeroCatalog(session, overrides);
            var exporter = new GltfPackageExporter(session, catalog, overrides);
            var request = new ExportRequest(hero, clips, Path.GetFullPath(output),
                IncludeHiddenMeshes: options.Has("--include-hidden"),
                KeepEveryFrame: options.Has("--keep-every-frame"),
                Overwrite: options.Has("--overwrite"));

            return Commands.Export(exporter, request, options.Verbose);
        }

        default:
            throw new UsageException($"Unknown command \"{options.Command}\".");
    }
}
catch (UsageException e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(CliArgs.Usage);
    return ExitCodes.Usage;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return ExitCodes.Failed;
}
catch (Exception e)
{
    if (e is AssetFailureException failure)
    {
        Console.Error.WriteLine($"{FailureKinds.Describe(failure.Kind)}: {failure.Message}");
        Console.Error.WriteLine($"Usual fix: {FailureKinds.Remedy(failure.Kind)}");
    }
    else
    {
        Console.Error.WriteLine($"Error: {e.Message}");
    }

    if (options.Verbose || options.Has("--report"))
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine(ErrorReport.Build(e, install?.Build, ParserInfo.Description, $"{options.Command} {string.Join(' ', options.Positional)}"));
    }
    else
    {
        Console.Error.WriteLine("Run again with --report for the full error report.");
    }

    return ExitCodes.Failed;
}

static GameInstall ResolveInstall(SteamGameLocator locator, CliArgs options)
{
    var folder = options.Value("--game") ?? Environment.GetEnvironmentVariable("DEADLOCK_TOOLS_GAME_DIR");
    if (folder is not null)
    {
        var result = locator.Validate(folder);
        return result.IsSuccess
            ? result.Value
            : throw new AssetFailureException(FailureKind.GameNotFound, folder, result.Error);
    }

    return locator.Detect()
        ?? throw new AssetFailureException(FailureKind.GameNotFound, "steam",
            $"Steam does not list Deadlock (app {SteamInf.AppId}) in any library. Pass --game <folder>.");
}

static OverridesFile? LoadOverrides(ILogger logger)
{
    var path = OverridesFile.BundledPath;
    if (!File.Exists(path))
    {
        logger.LogWarning("No overrides.json next to the executable; the tested build is unknown.");
        return null;
    }

    try
    {
        return OverridesFile.Load(path);
    }
    catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException)
    {
        logger.LogWarning("Ignoring {Path}: {Message}", path, e.Message);
        return null;
    }
}

internal static class ExitCodes
{
    public const int Ok = 0;
    public const int Warnings = 1;
    public const int Failed = 2;
    public const int Usage = 64;
}

internal sealed class UsageException(string message) : Exception(message);

internal static class Commands
{
    public static int Detect(GameInstall install, OverridesFile? overrides)
    {
        Console.WriteLine($"{Branding.ProductName} {Branding.AppVersion} ({Branding.Disclaimer})");
        Console.WriteLine($"Install:       {install.InstallFolder}");
        Console.WriteLine($"Steam library: {install.SteamLibrary ?? "(given by hand)"}");
        Console.WriteLine($"Archive:       {install.PakDirPath}");
        Console.WriteLine($"Game build:    {install.Build} ({install.VersionDate ?? "no date"})");
        Console.WriteLine($"Parser:        {ParserInfo.Description}");
        Console.WriteLine(overrides is null
            ? "Tested build:  unknown (no overrides.json)"
            : $"Tested build:  {overrides.LastTestedBuild}. {Compatibility.Describe(install.Build, overrides.LastTestedBuild)}");

        return overrides is not null && Compatibility.Compare(install.Build, overrides.LastTestedBuild) == BuildStatus.Tested
            ? ExitCodes.Ok
            : ExitCodes.Warnings;
    }

    public static int Heroes(HeroCatalog catalog, bool all)
    {
        var heroes = catalog.List();
        var shown = heroes.Where(h => all || (h.IsReleased && !catalog.IsHidden(h.Id))).OrderBy(static h => h.Name, StringComparer.OrdinalIgnoreCase).ToList();

        Console.WriteLine($"{"ID",-24} {"Name",-16} {(all ? $"{"State",-26} " : "")}Model");
        foreach (var hero in shown)
        {
            var name = hero.NameIsLocalized ? hero.Name : $"{hero.Name}*";
            var state = all ? $"{(hero.IsReleased ? "released" : $"{hero.DevelopmentState ?? "-"}{(hero.Disabled ? ",disabled" : "")}{(hero.InDevelopment ? ",in-dev" : "")}"),-26} " : "";
            Console.WriteLine($"{hero.Id,-24} {name,-16} {state}{hero.ModelPath ?? "(no model)"}");
        }

        Console.WriteLine();
        Console.WriteLine($"{shown.Count} shown; {heroes.Count(static h => h.IsReleased)} released of {heroes.Count} hero records.");
        if (shown.Any(static h => !h.NameIsLocalized))
        {
            Console.WriteLine("* no display name in the localization file; showing the ID.");
        }

        return ExitCodes.Ok;
    }

    public static int Clips(HeroCatalog catalog, string heroId, bool showUnreferenced)
    {
        var stopwatch = Stopwatch.StartNew();
        var detail = catalog.Load(heroId);
        stopwatch.Stop();

        Console.WriteLine($"{detail.Hero.Name} ({detail.Hero.Id}): {detail.Hero.ModelPath}");
        Console.WriteLine($"Bones: {detail.BoneCount}; roots: {string.Join(", ", detail.RootBones)}");
        Console.WriteLine($"Graphs: {string.Join(", ", detail.AnimationGraphs)}");
        Console.WriteLine($"Weapon: {(detail.Weapon.Meshes.Count > 0 ? string.Join(", ", detail.Weapon.Meshes) : "not found")} [{detail.Weapon.Confidence}] bones {string.Join(", ", detail.Weapon.Bones)}");
        Console.WriteLine();
        Console.WriteLine($"{"Group",-14} {"Clip",-44} {"Frames",6} {"FPS",5} {"Length",7}  Flags");

        foreach (var clip in detail.Clips.OrderBy(static c => c.Group).ThenBy(static c => c.Name, StringComparer.Ordinal))
        {
            var flags = !clip.Loaded ? "NOT LOADED" : clip.Additive ? "offset (additive)" : "";
            Console.WriteLine($"{clip.Group,-14} {clip.Name,-44} {clip.Frames,6} {clip.Fps,5:0.#} {clip.Duration,6:0.000}s  {flags}");
        }

        Console.WriteLine();
        Console.WriteLine($"{detail.Clips.Count} clips from the graphs ({detail.Clips.Count(static c => c.Additive)} additive, {detail.Clips.Count(static c => !c.Loaded)} not loaded), read in {stopwatch.ElapsedMilliseconds} ms.");
        Console.WriteLine($"{detail.UnreferencedClipPaths.Count} clip files in the same folders are not referenced by any graph{(showUnreferenced ? ":" : " (--unreferenced lists them).")}");
        if (showUnreferenced)
        {
            foreach (var path in detail.UnreferencedClipPaths)
            {
                Console.WriteLine($"  {path}");
            }
        }

        foreach (var warning in detail.Warnings)
        {
            Console.WriteLine($"Warning: {warning}");
        }

        return detail.Warnings.Count > 0 ? ExitCodes.Warnings : ExitCodes.Ok;
    }

    public static int Export(GltfPackageExporter exporter, ExportRequest request, bool verbose)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        var lastStep = "";
        var progress = new SyncProgress(p =>
        {
            // Only print a line when the step changes, unless verbose.
            if (verbose || p.Step != lastStep)
            {
                Console.Error.WriteLine($"  {p}");
                lastStep = p.Step;
            }
        });

        var result = exporter.Export(request, progress, cancel.Token);

        Console.WriteLine($"Package: {result.PackageFolder}");
        Console.WriteLine($"Files:   {result.FileCount}, {result.TotalBytes / 1024.0 / 1024.0:0.0} MB");
        Console.WriteLine($"Time:    {result.Elapsed.TotalSeconds:0.0} s");
        foreach (var warning in result.Warnings)
        {
            Console.WriteLine($"Warning: {warning}");
        }

        return result.Warnings.Count > 0 ? ExitCodes.Warnings : ExitCodes.Ok;
    }

    private sealed class SyncProgress(Action<JobProgress> report) : IProgress<JobProgress>
    {
        public void Report(JobProgress value) => report(value);
    }
}
