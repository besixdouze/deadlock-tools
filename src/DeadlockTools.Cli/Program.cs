using System.Diagnostics;
using System.Globalization;
using DeadlockTools.Cli;
using DeadlockTools.Core;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Index;
using DeadlockTools.Core.Maps;
using DeadlockTools.Core.Props;
using DeadlockTools.Core.Skeletons;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Audio;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Maps;
using DeadlockTools.Source2.Props;
using DeadlockTools.Source2.Index;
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

// Commands that talk to Blender, Unreal Engine or Unity, not the game: they work without a Deadlock install.
try
{
    switch (options.Command)
    {
        case "send":
            return BlenderCommand.Send(options);
        case "blender":
            return BlenderCommand.Blender(options);
        case "unreal":
            return UnrealCommand.Unreal(options);
        case "unity":
            return UnityCommand.Unity(options);
    }
}
catch (UsageException e)
{
    Console.Error.WriteLine(e.Message);
    return ExitCodes.Usage;
}

using var loggerFactory = LoggerFactory.Create(builder =>
{
    // Logs go to stderr so command output stays clean for scripts.
    builder.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
    builder.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
    builder.AddFilter(level => level >= (options.Verbose ? LogLevel.Debug : LogLevel.Warning));
    // VRF logs every missing file; the commands report those themselves, so its warnings show only when verbose.
    builder.AddFilter("vrf", options.Verbose ? LogLevel.Debug : LogLevel.Error);
});
var logger = loggerFactory.CreateLogger("cli");

GameInstall? install = null;
try
{
    var locator = new SteamGameLocator();
    install = ResolveInstall(locator, options);
    var overridesChoice = LoadOverrides(options, logger);
    var overrides = overridesChoice.File;

    switch (options.Command)
    {
        case "detect":
            return Commands.Detect(install, overridesChoice, options.Value("--db") ?? IndexStore.DefaultPath, options.Verbose);

        case "heroes":
        {
            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            return Commands.Heroes(new HeroCatalog(session, overrides), options.Has("--all"));
        }

        case "clips":
        {
            var hero = options.Positional.FirstOrDefault() ?? throw new UsageException("clips needs a hero, e.g. clips hero_haze");
            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            Func<HeroDetail> load = options.Has("--prop") ? () => Props(session, overrides, options, hero).Load(hero) : () => new HeroCatalog(session, overrides).Load(hero);
            return Commands.Clips(load, options.Has("--unreferenced"), options.Verbose);
        }

        case "props":
        {
            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            return Commands.Props(Props(session, overrides, options), options.Positional, options.Has("--all"));
        }

        case "maps":
        {
            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            return options.Value("--picture") is { } file
                ? Commands.MapPicture(new MapCatalog(session), options.Positional.FirstOrDefault() ?? throw new UsageException("--picture needs a map, e.g. maps midtown --picture midtown.webp"), file, StepPrinter(options.Verbose))
                : Commands.Maps(new MapCatalog(session));
        }

        case "audio":
        {
            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            return AudioCommand.List(new SoundCatalog(session, overrides), options);
        }

        case "export" when options.Has("--audio"):
        {
            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            return AudioCommand.Export(session, new SoundCatalog(session, overrides), options, StepPrinter(options.Verbose));
        }

        case "hero":
        {
            var hero = options.Positional.FirstOrDefault() ?? throw new UsageException("hero needs a hero, e.g. hero hero_haze");
            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            return Commands.Hero(new HeroCatalog(session, overrides), hero);
        }

        case "index":
        {
            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            using var store = IndexStore.Open(options.Value("--db") ?? IndexStore.DefaultPath);
            var diff = new AssetIndex(session, store, overrides).Refresh(StepPrinter(options.Verbose), CancellationToken.None, options.Has("--full"));
            return Commands.PrintDiff(diff, store);
        }

        case "changes":
        {
            using var store = IndexStore.Open(options.Value("--db") ?? IndexStore.DefaultPath);
            var diff = store.LastDiff();
            if (diff is null)
            {
                Console.WriteLine("No scan yet. Run the index command first.");
                return ExitCodes.Warnings;
            }

            return Commands.PrintDiff(diff, store);
        }

        case "doctor":
            return DoctorCommand.Run(options, install, overrides, loggerFactory);

        case "export":
        {
            var hero = options.Positional.FirstOrDefault() ?? throw new UsageException("export needs a hero, e.g. export hero_haze --out exports");
            var output = options.Value("--out") ?? throw new UsageException("export needs --out <folder>");
            var clips = (options.Value("--clips") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));
            var catalog = new HeroCatalog(session, overrides);
            var kind = options.Has("--map") ? AssetKind.Map : options.Has("--prop") ? AssetKind.Prop : AssetKind.Hero;
            var props = kind == AssetKind.Prop ? Props(session, overrides, options, hero) : new PropCatalog(session, overrides);
            var maps = new MapCatalog(session);
            var exporter = new GltfPackageExporter(session, catalog, overrides, props, maps);
            var request = new ExportRequest(hero, clips, Path.GetFullPath(output),
                IncludeHiddenMeshes: options.Has("--include-hidden"),
                KeepEveryFrame: options.Has("--keep-every-frame"),
                Overwrite: options.Has("--overwrite"),
                StartPose: options.Has("--start-clip") ? StartPose.Clip : StartPose.Rest,
                RestPoseWeapon: options.Has("--rest-weapon") ? RestPoseWeapon.Shown : RestPoseWeapon.Hidden,
                Kind: kind,
                NoClips: options.Has("--no-clips"),
                TextureSize: TextureSize(options),
                Squares: Squares(options));

            var code = Commands.Export(exporter, request, options.Verbose, out var exported);
            if (code == ExitCodes.Failed)
            {
                return code;
            }

            using (var store = IndexStore.Open(options.Value("--db") ?? IndexStore.DefaultPath))
            {
                store.Set("last_export_utc", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                store.Set("last_export_hero", kind switch
                {
                    AssetKind.Map => maps.Find(hero).Name,
                    AssetKind.Prop => props.Find(hero).Name,
                    _ => catalog.Find(hero).Name,
                });
            }

            if (options.Has("--send"))
            {
                // The export stands even if nobody is listening; the exit code reports the worse of the two.
                return Math.Max(code, BlenderCommand.SendTo(exported.ManifestPath, options, exported.Warnings));
            }

            return code;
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

static IProgress<JobProgress> StepPrinter(bool verbose)
{
    var last = "";
    return new Commands.SyncProgress(p =>
    {
        // One line per step on stderr; every counter tick only when verbose.
        var step = p.Total is null ? p.Step : p.Step.Split(' ')[0];
        if (verbose || step != last)
        {
            Console.Error.WriteLine($"  {p}");
            last = step;
        }
    });
}

// The list of props with what heroes carry in it, which comes from the index. The index is brought up to date first when
// it is behind the game, unless the prop asked for can be found without it.
static PropCatalog Props(GameSession session, OverridesFile? overrides, CliArgs options, string? wanted = null)
{
    var props = new PropCatalog(session, overrides);
    if (wanted is not null && props.TryFind(wanted) is not null)
    {
        return props;
    }

    using var store = IndexStore.Open(options.Value("--db") ?? IndexStore.DefaultPath);
    var heroes = store.LoadHeroes();
    if (store.Build != session.Install.Build || heroes.Count == 0 || heroes.Values.Any(static h => h.Things is null))
    {
        Console.Error.WriteLine("Reading what the heroes carry. This happens once after a patch.");
        new AssetIndex(session, store, overrides).Refresh(StepPrinter(options.Verbose), CancellationToken.None);
        heroes = store.LoadHeroes();
    }

    props.UseIndex(heroes.Values);
    return props;
}

static int TextureSize(CliArgs options) => options.Value("--texture-size") switch
{
    null => MapRules.DefaultTextureSize,
    "full" => 0,
    var text when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size >= 16 => size,
    var text => throw new UsageException($"--texture-size takes a number of pixels from 16, or full; not \"{text}\"."),
};

static IReadOnlySet<MapSquare>? Squares(CliArgs options) => options.Value("--squares") is not { } text ? null
    : MapRules.ParseSquares(text) ?? throw new UsageException($"--squares takes columns and rows such as -2..1,0..3; not \"{text}\".");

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

static OverridesChoice LoadOverrides(CliArgs options, ILogger logger)
{
    using var http = new HttpClient();
    http.DefaultRequestHeaders.UserAgent.ParseAdd($"{Branding.ExeName}/{Branding.AppVersion}");
    var provider = new OverridesProvider(http, OverridesProvider.ConfiguredUrl, Branding.DataFolder, OverridesFile.BundledPath);
    var choice = provider.LoadAsync(!options.Has("--offline"), CancellationToken.None).GetAwaiter().GetResult();
    foreach (var note in choice.Notes)
    {
        logger.LogDebug("{Note}", note);
    }

    if (choice.File is null)
    {
        logger.LogWarning("No valid overrides.json; the tested build is unknown.");
    }

    return choice;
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
    public static int Detect(GameInstall install, OverridesChoice overridesChoice, string indexPath, bool verbose)
    {
        var overrides = overridesChoice.File;
        Console.WriteLine($"{Branding.ProductName} {Branding.AppVersion} ({Branding.Disclaimer})");
        Console.WriteLine($"Install:       {install.InstallFolder}");
        Console.WriteLine($"Steam library: {install.SteamLibrary ?? "(given by hand)"}");
        Console.WriteLine($"Archive:       {install.PakDirPath}");
        Console.WriteLine($"Game build:    {install.Build} ({install.VersionDate ?? "no date"})");
        Console.WriteLine($"Parser:        {ParserInfo.Description}");
        Console.WriteLine(overrides is null
            ? "Tested build:  unknown (no valid overrides.json)"
            : $"Tested build:  {overrides.LastTestedBuild}. {Compatibility.Describe(install.Build, overrides.LastTestedBuild)}");
        Console.WriteLine($"Overrides:     {overridesChoice.Notes[^1]}");
        foreach (var note in verbose ? overridesChoice.Notes.SkipLast(1) : [])
        {
            Console.WriteLine($"               {note}");
        }

        if (File.Exists(indexPath))
        {
            using var store = IndexStore.Open(indexPath);
            Console.WriteLine($"Last scan:     {Stamp(store.Get("last_scan_utc"))} (build {store.Build?.ToString(CultureInfo.InvariantCulture) ?? "?"}){(store.Build is { } b && b != install.Build ? " - the game changed since; run index" : "")}");
            Console.WriteLine($"Last export:   {Stamp(store.Get("last_export_utc"))}{(store.Get("last_export_hero") is { } hero ? $", {hero}" : "")}");
        }
        else
        {
            Console.WriteLine("Last scan:     never (run index)");
        }

        return overrides is not null && Compatibility.Compare(install.Build, overrides.LastTestedBuild) == BuildStatus.Tested
            ? ExitCodes.Ok
            : ExitCodes.Warnings;

        static string Stamp(string? utc) =>
            DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "never";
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

    /// <param name="words">All of them must appear in a prop's name, ID or group.</param>
    public static int Props(PropCatalog catalog, IReadOnlyList<string> words, bool all)
    {
        var stopwatch = Stopwatch.StartNew();
        var props = catalog.List();
        stopwatch.Stop();
        var shown = props
            .Where(p => all || words.Count > 0 || p.Kind < PropKind.Scenery)
            .Where(p => words.All(w => PropRules.Matches(p, w)))
            .ToList();

        foreach (var group in shown.GroupBy(static p => p.Kind))
        {
            Console.WriteLine($"{PropRules.Title(group.Key)} ({group.Count():N0})");
            foreach (var prop in group)
            {
                Console.WriteLine($"  {prop.Name + (prop.NameIsOfficial ? "" : "*"),-44} {prop.Id}{(prop.CutOut?.GameName is { } name ? $"  \"{name}\"" : "")}");
            }

            Console.WriteLine();
        }

        Console.WriteLine($"{shown.Count:N0} shown of {props.Count:N0}, listed in {stopwatch.ElapsedMilliseconds} ms. * the game has no display name; this one is made from the file name.");
        return shown.Count > 0 ? ExitCodes.Ok : ExitCodes.Warnings;
    }

    public static int Maps(MapCatalog catalog)
    {
        var maps = catalog.List();
        foreach (var map in maps)
        {
            Console.WriteLine($"  {map.Name,-24} {map.Id,-24} {map.ArchiveBytes / 1e6,7:N0} MB in the game");
        }

        Console.WriteLine();
        Console.WriteLine($"{Plural.Of(maps.Count, "map")}. The names are made from the file names; the game's text files have none.");
        return maps.Count > 0 ? ExitCodes.Ok : ExitCodes.Warnings;
    }

    /// <summary>Draws a map from above into a file.</summary>
    public static int MapPicture(MapCatalog catalog, string name, string file, IProgress<JobProgress> progress)
    {
        var stopwatch = Stopwatch.StartNew();
        var map = catalog.Find(name);
        var view = MapCatalog.TopView(map, progress, CancellationToken.None);
        File.WriteAllBytes(file, view.Picture);
        Console.WriteLine($"{map.Name} from above in {Path.GetFullPath(file)}: squares {view.Squares.First.X}..{view.Squares.Last.X},{view.Squares.First.Y}..{view.Squares.Last.Y}, {view.Picture.Length / 1024} KB, {stopwatch.Elapsed.TotalSeconds:0} s.");
        return ExitCodes.Ok;
    }

    public static int Clips(Func<HeroDetail> load, bool showUnreferenced, bool verbose = false)
    {
        var stopwatch = Stopwatch.StartNew();
        var detail = load();
        stopwatch.Stop();

        Console.WriteLine($"{detail.Hero.Name} ({detail.Hero.Id}): {detail.Hero.ModelPath}");
        Console.WriteLine($"Bones: {detail.BoneCount}; roots: {string.Join(", ", detail.RootBones)}");
        Console.WriteLine($"Graphs: {string.Join(", ", detail.AnimationGraphs)}");
        Console.WriteLine($"Weapon: {(detail.Weapon.Parts.Count > 0 ? string.Join(", ", detail.Weapon.Parts) : "not found")} [{detail.Weapon.Confidence}] bones {string.Join(", ", detail.Weapon.Bones)}");
        Console.WriteLine($"Other held items: {(detail.HeldItems.Count > 0 ? string.Join(", ", detail.HeldItems) : "none")}");
        Console.WriteLine();
        Console.WriteLine($"{"Group",-14} {"Clip",-44} {"Frames",6} {"FPS",5} {"Length",7}  Flags{(verbose ? "                Skeleton" : "")}");

        foreach (var clip in detail.Clips.OrderBy(static c => c.Group).ThenBy(static c => c.Name, StringComparer.Ordinal))
        {
            var flags = !clip.Shipped ? "not in the game files" : !clip.Loaded ? "NOT READABLE" : clip.Additive ? "offset (additive)" : "";
            Console.WriteLine($"{clip.Group,-14} {clip.Name,-44} {clip.Frames,6} {clip.Fps,5:0.#} {clip.Duration,6:0.000}s  {(verbose ? $"{flags,-21} {clip.Skeleton}" : flags)}");
        }

        if (verbose)
        {
            Console.WriteLine();
            foreach (var group in detail.Clips.Where(static c => c.Loaded).GroupBy(static c => c.Skeleton).OrderByDescending(static g => g.Count()))
            {
                Console.WriteLine($"{group.Count(),4} clips on skeleton {group.Key}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"{detail.Clips.Count} clips {(detail.AnimationGraphs.Count > 0 ? "from the graphs" : "stored in the model")} ({detail.Clips.Count(static c => c.Additive)} additive, {detail.Clips.Count(static c => !c.Loaded)} not loaded), read in {stopwatch.ElapsedMilliseconds} ms.");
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

    /// <summary>Everything the detection used, so an uncertain answer can be checked by hand.</summary>
    public static int Hero(HeroCatalog catalog, string heroId)
    {
        var detail = catalog.Load(heroId);
        var cloth = detail.RootBones.Count(SkeletonNames.IsClothBone);

        Console.WriteLine($"{detail.Hero.Name} ({detail.Hero.Id}): {detail.Hero.ModelPath}");
        Console.WriteLine($"State:  {detail.Hero.DevelopmentState}{(detail.Hero.IsReleased ? " (released)" : "")}; weapon ability {detail.Hero.WeaponAbility ?? "-"}");
        Console.WriteLine($"Bones:  {detail.BoneCount}; roots: {string.Join(", ", detail.RootBones.Where(static b => !SkeletonNames.IsClothBone(b)))}{(cloth > 0 ? $" and {cloth} cloth bones" : "")}");
        Console.WriteLine($"Graphs: {string.Join(", ", detail.AnimationGraphs)}");
        Console.WriteLine($"Clips:  {detail.Clips.Count} ({detail.Clips.Count(static c => !c.Loaded)} not loaded)");
        Console.WriteLine();
        Console.WriteLine($"{"Mesh",-28} {"Material section",-30} {"Verts",6} {"Shown",5} {"Weapon",7}  {"Verdict",-9} Reason");
        foreach (var mesh in detail.Meshes)
        {
            foreach (var section in detail.Weapon.Sections.Where(s => s.MeshIndex == mesh.Index && s.MeshName == mesh.Name))
            {
                Console.WriteLine($"{mesh.Name,-28} {section.Material,-30} {section.VertexCount,6} {(mesh.VisibleByDefault ? "yes" : "no"),5} {section.Score,7:P0}  {section.Confidence,-9} {section.Reason}");
            }

            if (mesh.BodyGroupChoices.Count > 0)
            {
                Console.WriteLine($"{"",29}body groups: {string.Join(", ", mesh.BodyGroupChoices)}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Weapon: {(detail.Weapon.Parts.Count > 0 ? string.Join(", ", detail.Weapon.Parts) : "not found")} [{detail.Weapon.Confidence}]");
        Console.WriteLine($"        {detail.Weapon.Explanation}");
        Console.WriteLine($"        bones: {string.Join(", ", detail.Weapon.Bones)}");
        foreach (var source in detail.Weapon.BoneSources)
        {
            Console.WriteLine($"        weapon bones under {source.Root}: {source.Why}");
        }
        Console.WriteLine($"Other held items: {(detail.HeldItems.Count > 0 ? string.Join(", ", detail.HeldItems) : "none")}");
        Console.WriteLine($"Related models: {(detail.RelatedModels.Count > 0 ? string.Join(", ", detail.RelatedModels) : "none")}");
        Console.WriteLine();
        foreach (var material in detail.Materials)
        {
            Console.WriteLine($"Material {material.Path}: {material.Shader ?? "NOT LOADED"}");
        }

        foreach (var warning in detail.Warnings)
        {
            Console.WriteLine($"Warning: {warning}");
        }

        return detail.Warnings.Count > 0 ? ExitCodes.Warnings : ExitCodes.Ok;
    }

    public static int Export(GltfPackageExporter exporter, ExportRequest request, bool verbose, out ExportResult result)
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

        result = exporter.Export(request, progress, cancel.Token);

        Console.WriteLine($"Package: {result.PackageFolder}");
        Console.WriteLine($"Files:   {result.FileCount}, {result.TotalBytes / 1024.0 / 1024.0:0.0} MB");
        Console.WriteLine($"Time:    {result.Elapsed.TotalSeconds:0.0} s");
        foreach (var warning in result.Warnings)
        {
            Console.WriteLine($"Warning: {warning}");
        }

        return result.Warnings.Count > 0 ? ExitCodes.Warnings : ExitCodes.Ok;
    }

    public static int PrintDiff(IndexDiff diff, IndexStore store)
    {
        var heroes = store.LoadHeroes().Values.ToList();
        Console.WriteLine($"Index:    {store.Path}");
        Console.WriteLine($"Scanned:  {diff.ScannedUtc.ToLocalTime():yyyy-MM-dd HH:mm} in {diff.Elapsed.TotalSeconds:0.0} s, {diff.EntryCount:N0} files in the archive.");
        Console.WriteLine(diff.FirstScan
            ? $"First scan of build {diff.ToBuild}."
            : diff.FromBuild == diff.ToBuild ? $"Build {diff.ToBuild}, same as the last scan." : $"Build {diff.FromBuild} -> {diff.ToBuild}.");
        Console.WriteLine($"Heroes:   {heroes.Count} records with a model, {heroes.Count(static h => h.Released)} released; {diff.HeroesReindexed} read in this scan.");

        var failed = heroes.Where(static h => h.Error is not null).ToList();
        foreach (var hero in failed)
        {
            Console.WriteLine($"  Failed: {hero.Name} ({hero.Id}): {hero.Error}");
        }

        if (!diff.FirstScan)
        {
            Console.WriteLine();
            if (!diff.HasChanges)
            {
                Console.WriteLine("Nothing changed since the last scan.");
            }
            else
            {
                Console.WriteLine($"{"Kind",-12} {"Added",8} {"Removed",8} {"Modified",9}");
                foreach (var (kind, added, removed, modified) in diff.CountsByKind())
                {
                    Console.WriteLine($"{kind,-12} {added,8:N0} {removed,8:N0} {modified,9:N0}");
                }

                if (diff.ChangedArchives.Count > 0)
                {
                    Console.WriteLine($"Archives rewritten: {string.Join(", ", diff.ChangedArchives)}");
                }

                Console.WriteLine();
                Console.WriteLine(diff.Heroes.Count == 0 ? "No hero is affected." : "Heroes affected:");
                foreach (var change in diff.Heroes.OrderBy(static h => h.Name, StringComparer.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"  {change.Name} ({change.HeroId}): {change.What}");
                }
            }
        }

        return failed.Any(static h => h.Released) ? ExitCodes.Warnings : ExitCodes.Ok;
    }

    public sealed class SyncProgress(Action<JobProgress> report) : IProgress<JobProgress>
    {
        public void Report(JobProgress value) => report(value);
    }

    /// <summary>Reports on the calling thread, unlike Progress&lt;T&gt;, so lines print in order.</summary>
    public sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
