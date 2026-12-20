using System.Diagnostics;
using System.Globalization;
using DeadlockTools.Core;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Doctor;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Index;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Doctor;
using DeadlockTools.Source2.Index;
using DeadlockTools.Source2.Vpk;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.Cli;

/// <summary>
/// doctor: scan the index, check every released hero, optionally import every test package in Blender, compare
/// with baselines/last-good.json and write patch-report.md. Exit 0 clean, 1 warnings, 2 failures.
/// </summary>
internal static class DoctorCommand
{
    public const string DefaultBaseline = "baselines/last-good.json";
    public const string DefaultReport = "patch-report.md";

    public static int Run(CliArgs options, GameInstall install, OverridesFile? overrides, ILoggerFactory loggerFactory)
    {
        var inv = CultureInfo.InvariantCulture;
        var baselinePath = Path.GetFullPath(options.Value("--baseline") ?? DefaultBaseline);
        var reportPath = Path.GetFullPath(options.Value("--report-file") ?? DefaultReport);
        var blender = options.Value("--blender");
        var keep = options.Has("--keep") || options.Value("--out") is not null;
        var exportFolder = Path.GetFullPath(options.Value("--out")
            ?? Path.Combine(Path.GetTempPath(), $"{Branding.DataFolderName}-doctor", install.Build.ToString(inv)));

        if (blender is not null && !File.Exists(blender))
        {
            throw new UsageException($"--blender {blender} does not exist.");
        }

        Console.WriteLine($"{Branding.ProductName} {Branding.AppVersion} doctor ({Branding.Disclaimer})");
        Console.WriteLine($"Game build {install.Build}, {ParserInfo.Description}, tested build {overrides?.LastTestedBuild.ToString(inv) ?? "unknown"}.");

        using var session = GameSession.Open(install, loggerFactory.CreateLogger("vrf"));

        IndexDiff index;
        using (var store = IndexStore.Open(options.Value("--db") ?? IndexStore.DefaultPath))
        {
            index = new AssetIndex(session, store, overrides).Refresh(new Commands.SyncProgress(static _ => { }), CancellationToken.None);
            Console.WriteLine(index.FirstScan
                ? $"Index: first scan, {index.EntryCount:N0} files."
                : index.HasChanges ? $"Index: {index.Changes.Count:N0} files changed since the last scan; {index.Heroes.Count} heroes affected." : "Index: nothing changed since the last scan.");
        }

        var progress = new Commands.SyncProgress(p => Console.Error.WriteLine($"  {p.Current,2}/{p.Total} {p.Step}"));
        var run = new DoctorRunner(session, overrides).Run(exportFolder, options.Positional, index, progress, CancellationToken.None);

        Dictionary<string, BlenderHeroCheck>? blenderChecks = null;
        if (blender is not null)
        {
            blenderChecks = RunBlender(blender, run, Path.Combine(Path.GetDirectoryName(reportPath)!, "renders", $"doctor-{install.Build}"));
        }

        Baseline? baseline = null;
        string? baselineDescription = null;
        if (File.Exists(baselinePath))
        {
            try
            {
                baseline = Baseline.FromJson(File.ReadAllText(baselinePath));
                baselineDescription = $"{Path.GetFileName(baselinePath)} (build {baseline.GameBuild}, {baseline.Heroes.Count} heroes, {baseline.CreatedUtc.ToLocalTime():yyyy-MM-dd})";
            }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException)
            {
                Console.Error.WriteLine($"The baseline {baselinePath} was ignored: {e.Message}");
            }
        }

        // A partial run (named heroes) compares only those heroes, so the others do not count as removed.
        var compared = baseline is not null && options.Positional.Count > 0
            ? baseline with { Heroes = new SortedDictionary<string, BaselineHero>(baseline.Heroes.Where(kv => run.Heroes.Any(h => h.Id == kv.Key)).ToDictionary(), StringComparer.Ordinal) }
            : baseline;

        var findings = BaselineComparer.Compare(compared, run, overrides);
        foreach (var check in blenderChecks?.Values.AsEnumerable() ?? [])
        {
            var name = run.Heroes.First(h => h.Id == check.HeroId).Name;
            if (!check.Ok)
            {
                findings.Add(new Finding(Severity.Failure, "Blender import", check.HeroId, $"{name}: {FailureKinds.Describe(FailureKind.BlenderImport)}: {string.Join("; ", check.Problems)}"));
            }

            foreach (var warning in check.Warnings)
            {
                findings.Add(new Finding(Severity.Warning, "Weapon position", check.HeroId, $"{name}: {warning}."));
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        File.WriteAllText(reportPath, PatchReport.Write(run, findings, baselineDescription, blenderChecks));
        var exit = BaselineComparer.ExitCode(findings);

        Console.WriteLine();
        Console.WriteLine($"Checked {run.Heroes.Count} released heroes in {(run.Elapsed.TotalSeconds < 90 ? $"{run.Elapsed.TotalSeconds:0} s" : $"{run.Elapsed.TotalMinutes:0.0} min")}{(blenderChecks is null ? "" : ", each also imported in Blender")}.");
        foreach (var group in findings.Where(static f => f.Severity != Severity.Note).GroupBy(static f => (f.Severity, f.Category)).OrderByDescending(static g => g.Key.Severity))
        {
            Console.WriteLine($"  {(group.Key.Severity == Severity.Failure ? "FAIL" : "warn")} {group.Key.Category}: {group.Count()}");
        }

        Console.WriteLine($"Report: {reportPath}");
        Console.WriteLine($"Result: {(exit switch { 0 => "clean", 1 => "warnings", _ => "failures" })} (exit {exit}).");

        if (options.Has("--update-baseline"))
        {
            if (exit == ExitCodes.Failed)
            {
                Console.WriteLine("The baseline was not updated: fix the failures first, so a broken run never becomes the reference.");
            }
            else if (options.Positional.Count > 0)
            {
                Console.WriteLine("The baseline was not updated: it must cover every released hero, so run doctor without naming heroes.");
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(baselinePath)!);
                File.WriteAllText(baselinePath, Baseline.From(run).ToJson());
                Console.WriteLine($"Baseline updated: {baselinePath}");
            }
        }

        if (keep)
        {
            Console.WriteLine($"Test packages: {exportFolder}");
        }
        else
        {
            TryDelete(exportFolder);
        }

        return exit;
    }

    /// <summary>One Blender process imports every package (tools/blender/doctor_check.py) and writes one result file per hero.</summary>
    private static Dictionary<string, BlenderHeroCheck> RunBlender(string blender, DoctorRun run, string rendersFolder)
    {
        var script = FindScript("doctor_check.py");
        var packages = run.Heroes.Where(static h => h.PackageFolder is not null).ToList();
        Directory.CreateDirectory(rendersFolder);
        Console.Error.WriteLine($"  Blender: importing {packages.Count} packages ...");

        var start = new ProcessStartInfo(blender) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[] { "--background", "--factory-startup", "--python", script, "--", rendersFolder })
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var hero in packages)
        {
            start.ArgumentList.Add($"{hero.Id}={hero.PackageFolder}");
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {blender}.");
        process.OutputDataReceived += static (_, e) =>
        {
            if (e.Data?.StartsWith("DOCTOR ", StringComparison.Ordinal) == true)
            {
                Console.Error.WriteLine($"  {e.Data[7..]}");
            }
        };
        var errors = new List<string>();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is { Length: > 0 })
            {
                lock (errors)
                {
                    errors.Add(e.Data);
                }
            }
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();

        var results = new Dictionary<string, BlenderHeroCheck>(StringComparer.Ordinal);
        foreach (var hero in packages)
        {
            var file = Path.Combine(rendersFolder, hero.Id, "verify_result.json");
            results[hero.Id] = File.Exists(file)
                ? BlenderHeroCheck.FromJson(hero.Id, File.ReadAllText(file))
                : new BlenderHeroCheck(hero.Id, false, null, 0, null, null,
                    [$"Blender wrote no result (exit {process.ExitCode}){(errors.Count > 0 ? ": " + errors[^1] : "")}"]);
        }

        Console.Error.WriteLine($"  Blender: done, renders in {rendersFolder}");
        return results;
    }

    /// <summary>tools/blender next to the executable, else in the repository the command runs from.</summary>
    private static string FindScript(string name)
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "tools", "blender", name);
        if (File.Exists(beside))
        {
            return beside;
        }

        for (var folder = new DirectoryInfo(Environment.CurrentDirectory); folder is not null; folder = folder.Parent)
        {
            var candidate = Path.Combine(folder.FullName, "tools", "blender", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"tools/blender/{name} was not found next to the executable or in this folder's parents.");
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"Could not remove the test packages in {folder}: {e.Message}");
        }
    }
}
