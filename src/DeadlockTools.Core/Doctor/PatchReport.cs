using System.Globalization;
using System.Text;
using System.Text.Json;
using DeadlockTools.Core.Index;
using DeadlockTools.Core.Weapons;

namespace DeadlockTools.Core.Doctor;

/// <summary>What the headless Blender check found for one package (tools/blender/verify_package.py, verify_result.json).</summary>
/// <param name="FrozenShare">Share of visible vertices that did not move between the bind pose and the test clip.</param>
/// <param name="WeaponToHand">Nearest weapon vertex to a hand bone in the test clip, metres; null without a weapon.</param>
public sealed record BlenderHeroCheck(string HeroId, bool Ok, double? Height, int Actions, double? FrozenShare, double? WeaponToHand, IReadOnlyList<string> Problems)
{
    /// <summary>Worth a look, not a failure, e.g. the weapon position could not be measured.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Reads verify_result.json. The script writes snake_case keys; unknown keys are ignored.</summary>
    public static BlenderHeroCheck FromJson(string heroId, string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var checks = root.TryGetProperty("checks", out var c) ? c : default;

        double? Number(JsonElement parent, string name) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        List<string> Strings(string name) => root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Select(static e => e.GetString() ?? "")]
            : [];
        var problems = Strings("problems");
        var actions = checks.ValueKind == JsonValueKind.Object && checks.TryGetProperty("actions", out var a) && a.ValueKind == JsonValueKind.Array ? a.GetArrayLength() : 0;

        return new BlenderHeroCheck(heroId, root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True,
            Number(checks, "height_m"), actions, Number(checks, "frozen_share"), Number(checks, "weapon_to_hand_m"), problems)
        {
            Warnings = Strings("warnings"),
        };
    }
}

/// <summary>Writes patch-report.md: the findings first, then every hero, then what the index saw change.</summary>
public static class PatchReport
{
    private static readonly string[] Order =
    [
        "Errors", "Blender import", "Game build", "Weapon position", "Height changed", "Baseline", "Heroes added", "Heroes removed", "Models moved", "Clip counts dropped",
        "Missing clips", "Weapon confidence lost", "Weapon not found", "Missing textures", "Unknown shaders", "Models changed", "Weapon changed",
    ];

    public static string Write(DoctorRun run, IReadOnlyList<Finding> findings, string? baselineDescription, IReadOnlyDictionary<string, BlenderHeroCheck>? blender)
    {
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        var exit = BaselineComparer.ExitCode(findings);
        var failed = run.Heroes.Count(h => h.Failed || blender?.GetValueOrDefault(h.Id) is { Ok: false });
        var warned = findings.Where(static f => f.Severity == Severity.Warning && f.HeroId is not null).Select(static f => f.HeroId).Distinct().Count();

        text.AppendLine(inv, $"# Patch report: Deadlock build {run.GameBuild}");
        text.AppendLine();
        text.AppendLine(inv, $"{Branding.ProductName} {run.AppVersion}, {run.Parser}, tested build {run.TestedBuild?.ToString(inv) ?? "unknown"}. Run {run.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}, {run.Heroes.Count} released heroes in {run.Elapsed.TotalSeconds:0} s.");
        text.AppendLine();
        text.AppendLine(inv, $"**Result: {(exit switch { 0 => "clean", 1 => "warnings", _ => "failures" })}** (exit {exit}). {run.Heroes.Count - failed} of {run.Heroes.Count} heroes exported and passed the structural checks{(blender is null ? "" : " and the Blender check")}; {failed} failed; {warned} have warnings.");
        text.AppendLine(inv, $"Compared with: {baselineDescription ?? "no baseline"}.");
        text.AppendLine();

        text.AppendLine("## Findings");
        text.AppendLine();
        var shown = findings.Where(static f => f.Severity != Severity.Note).ToList();
        if (shown.Count == 0)
        {
            text.AppendLine("Nothing to fix.");
            text.AppendLine();
        }

        foreach (var group in shown.GroupBy(static f => f.Category).OrderBy(static g => Array.IndexOf(Order, g.Key) is var i and >= 0 ? i : 99))
        {
            text.AppendLine(inv, $"### {group.Key} ({group.Count()})");
            text.AppendLine();
            foreach (var finding in group)
            {
                text.AppendLine(inv, $"- {(finding.Severity == Severity.Failure ? "**Failure.** " : "")}{finding.Message}");
            }

            text.AppendLine();
        }

        text.AppendLine("## Every hero");
        text.AppendLine();
        text.AppendLine(blender is null
            ? "| Hero | Bones | Clips | Weapon | Test clip | Export | Rigged | Result |"
            : "| Hero | Bones | Clips | Weapon | Test clip | Export | Rigged | Blender | Result |");
        text.AppendLine(blender is null ? "| --- | ---: | ---: | --- | --- | ---: | --- | --- |" : "| --- | ---: | ---: | --- | --- | ---: | --- | --- | --- |");
        foreach (var hero in run.Heroes.OrderBy(static h => h.Name, StringComparer.OrdinalIgnoreCase))
        {
            var weapon = hero.Weapon.Length > 0 ? $"{Short(hero.Weapon)} ({hero.WeaponConfidence.ToString().ToLowerInvariant()})" : $"none ({hero.WeaponConfidence.ToString().ToLowerInvariant()})";
            var export = hero.ExportSeconds is { } s ? $"{s:0.0} s, {hero.ExportBytes / 1048576.0:0.0} MB" : "-";
            var rigged = hero.Package is null ? "-" : hero.Package.Rigged ? $"yes ({hero.Package.Joints} joints)" : "**no**";
            var check = blender?.GetValueOrDefault(hero.Id);
            var blenderCell = check is null ? "not run" : check.Ok
                ? $"ok, {check.Height:0.00} m{(check.WeaponToHand is { } d ? $", weapon {d * 100:0} cm from a hand" : "")}"
                : $"**{string.Join("; ", check.Problems)}**";
            var heroWarnings = findings.Any(f => f.HeroId == hero.Id && f.Severity == Severity.Warning);
            var result = hero.Failed || check is { Ok: false } ? "**failed**" : heroWarnings ? "warning" : "ok";
            var clip = hero.TestClip is null ? "-" : hero.TestClip[(hero.TestClip.LastIndexOf('/') + 1)..];

            text.Append(inv, $"| {hero.Name} | {hero.Bones} | {hero.Clips} | {weapon} | {clip} | {export} | {rigged} |");
            text.AppendLine(blender is null ? $" {result} |" : $" {blenderCell} | {result} |");
        }

        text.AppendLine();

        if (run.Index is { } index)
        {
            text.AppendLine("## What changed in the game files");
            text.AppendLine();
            if (index.FirstScan)
            {
                text.AppendLine(inv, $"First scan of build {index.ToBuild}: {index.EntryCount:N0} files indexed. The next scan will list what a patch changed.");
            }
            else if (!index.HasChanges)
            {
                text.AppendLine(inv, $"Nothing changed since the scan of {index.ScannedUtc.ToLocalTime():yyyy-MM-dd HH:mm}.");
            }
            else
            {
                text.AppendLine(inv, $"Build {index.FromBuild} -> {index.ToBuild}.");
                text.AppendLine();
                text.AppendLine("| Kind | Added | Removed | Modified |");
                text.AppendLine("| --- | ---: | ---: | ---: |");
                foreach (var (kind, added, removed, modified) in index.CountsByKind())
                {
                    text.AppendLine(inv, $"| {kind} | {added:N0} | {removed:N0} | {modified:N0} |");
                }

                if (index.ChangedArchives.Count > 0)
                {
                    text.AppendLine();
                    text.AppendLine(inv, $"Archives rewritten: {string.Join(", ", index.ChangedArchives)}.");
                }

                text.AppendLine();
                foreach (var change in index.Heroes)
                {
                    text.AppendLine(inv, $"- {change.Name}: {change.What}");
                }
            }

            text.AppendLine();
        }

        var notes = findings.Where(static f => f.Severity == Severity.Note).ToList();
        if (notes.Count > 0)
        {
            text.AppendLine("## Notes");
            text.AppendLine();
            foreach (var group in notes.GroupBy(static f => f.Category))
            {
                text.AppendLine(inv, $"{group.Key}:");
                text.AppendLine();
                foreach (var note in group)
                {
                    text.AppendLine(inv, $"- {note.Message}");
                }

                text.AppendLine();
            }
        }

        text.AppendLine("Fixing: a wrong name, weapon or default clip is an edit to `data/overrides.json`. A parse failure needs a newer");
        text.AppendLine("ValveResourceFormat (update both packages together). Anything else is a code fix in `DeadlockTools.Source2`.");
        return text.ToString();

        static string Short(string weapon) => weapon.Length > 60 ? weapon[..57] + "..." : weapon;
    }
}
