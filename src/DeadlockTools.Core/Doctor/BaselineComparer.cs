using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Weapons;

namespace DeadlockTools.Core.Doctor;

/// <summary>Turns a doctor run and the last good baseline into findings. Pure; the rules are the patch-day checklist.</summary>
public static class BaselineComparer
{
    public const double ClipDropThreshold = 0.10;

    /// <summary>A weapon further than this from every hand in the start clip is worth a look.</summary>
    public const double WeaponToHandM = 0.30;

    /// <summary>How much further than the baseline a weapon may drift before it is reported again.</summary>
    public const double WeaponDriftM = 0.10;

    public const double HeightChangeThreshold = 0.10;

    public static List<Finding> Compare(Baseline? baseline, DoctorRun run, OverridesFile? overrides = null,
        IReadOnlyDictionary<string, BlenderHeroCheck>? blender = null)
    {
        var findings = new List<Finding>();
        CompareBlender(baseline, run, blender, findings);

        if (run.TestedBuild is { } tested && tested != run.GameBuild)
        {
            findings.Add(new Finding(Severity.Warning, "Game build", null,
                $"The game is build {run.GameBuild}; the data was tested against {tested}. Accept this run as the new baseline once the findings are handled."));
        }

        foreach (var hero in run.Heroes)
        {
            foreach (var error in hero.Errors)
            {
                findings.Add(new Finding(Severity.Failure, "Errors", hero.Id, $"{hero.Name}: {FailureKinds.Describe(error.Kind)}: {error.Message}"));
            }

            foreach (var problem in hero.Package?.Problems ?? [])
            {
                findings.Add(new Finding(Severity.Failure, "Errors", hero.Id, $"{hero.Name}: test export: {problem}"));
            }

            if (hero.MissingTextures.Count > 0)
            {
                findings.Add(new Finding(Severity.Warning, "Missing textures", hero.Id,
                    $"{hero.Name}: {hero.MissingTextures.Count} texture(s) the materials name are not in the game files: {string.Join(", ", hero.MissingTextures.Take(5))}{(hero.MissingTextures.Count > 5 ? ", ..." : "")}."));
            }

            var confirmedNone = overrides?.For(hero.Id)?.WeaponMeshes is { Count: 0 };
            if (hero.WeaponConfidence == WeaponConfidence.NotFound && !confirmedNone && hero.Errors.Count == 0)
            {
                findings.Add(new Finding(Severity.Warning, "Weapon not found", hero.Id, $"{hero.Name}: {hero.WeaponExplanation}"));
            }
        }

        if (baseline is null)
        {
            findings.Add(new Finding(Severity.Warning, "Baseline", null,
                "There is no baseline to compare with. Check this report, then run doctor --update-baseline to accept it."));
            foreach (var hero in run.Heroes.Where(static h => h.MissingClips.Count > 0))
            {
                findings.Add(new Finding(Severity.Note, "Missing clips", hero.Id, $"{hero.Name}: {string.Join(", ", hero.MissingClips)}"));
            }

            return findings;
        }

        var current = run.Heroes.ToDictionary(static h => h.Id, StringComparer.Ordinal);

        foreach (var hero in run.Heroes.Where(h => !baseline.Heroes.ContainsKey(h.Id)))
        {
            findings.Add(new Finding(Severity.Warning, "Heroes added", hero.Id, $"{hero.Name} ({hero.Id}) is new: {hero.Bones} bones, {hero.Clips} clips, weapon {Describe(hero.Weapon, hero.WeaponConfidence)}."));
        }

        foreach (var (id, old) in baseline.Heroes.Where(kv => !current.ContainsKey(kv.Key)))
        {
            findings.Add(new Finding(Severity.Warning, "Heroes removed", id, $"{old.Name} ({id}) is no longer a released hero."));
        }

        foreach (var hero in run.Heroes)
        {
            if (!baseline.Heroes.TryGetValue(hero.Id, out var old) || hero.Errors.Count > 0)
            {
                continue;
            }

            if (!string.Equals(old.Model, hero.Model, StringComparison.OrdinalIgnoreCase))
            {
                findings.Add(new Finding(Severity.Warning, "Models moved", hero.Id, $"{hero.Name}: {old.Model} -> {hero.Model}."));
            }
            else if (old.ModelCrc is { } oldCrc && hero.ModelCrc is { } crc && oldCrc != crc)
            {
                findings.Add(new Finding(Severity.Note, "Models changed", hero.Id, $"{hero.Name}: the model file changed (bones {old.Bones} -> {hero.Bones})."));
            }

            if (old.Clips > 0 && hero.Clips < old.Clips * (1 - ClipDropThreshold))
            {
                findings.Add(new Finding(Severity.Warning, "Clip counts dropped", hero.Id,
                    $"{hero.Name}: {old.Clips} -> {hero.Clips} clips ({(old.Clips - hero.Clips) / (double)old.Clips:P0} fewer)."));
            }

            var newlyMissing = hero.MissingClips.Except(old.MissingClips, StringComparer.OrdinalIgnoreCase).ToList();
            if (newlyMissing.Count > 0)
            {
                findings.Add(new Finding(Severity.Warning, "Missing clips", hero.Id, $"{hero.Name}: newly missing {string.Join(", ", newlyMissing)}."));
            }

            if (Rank(hero.WeaponConfidence) < Rank(old.WeaponConfidence))
            {
                findings.Add(new Finding(Severity.Warning, "Weapon confidence lost", hero.Id,
                    $"{hero.Name}: {Describe(old.Weapon, old.WeaponConfidence)} -> {Describe(hero.Weapon, hero.WeaponConfidence)}."));
            }
            else if (!string.Equals(old.Weapon, hero.Weapon, StringComparison.OrdinalIgnoreCase))
            {
                findings.Add(new Finding(Severity.Note, "Weapon changed", hero.Id, $"{hero.Name}: {Describe(old.Weapon, old.WeaponConfidence)} -> {Describe(hero.Weapon, hero.WeaponConfidence)}."));
            }
        }

        var known = baseline.KnownShaders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var shader in run.Heroes.SelectMany(static h => h.Shaders).Distinct(StringComparer.OrdinalIgnoreCase).Where(s => !known.Contains(s)))
        {
            var users = run.Heroes.Where(h => h.Shaders.Contains(shader, StringComparer.OrdinalIgnoreCase)).Select(static h => h.Name);
            findings.Add(new Finding(Severity.Warning, "Unknown shaders", null, $"{shader}, used by {string.Join(", ", users)}."));
        }

        return findings;
    }

    private static void CompareBlender(Baseline? baseline, DoctorRun run, IReadOnlyDictionary<string, BlenderHeroCheck>? blender, List<Finding> findings)
    {
        foreach (var hero in run.Heroes)
        {
            if (blender?.GetValueOrDefault(hero.Id) is not { } check)
            {
                continue;
            }

            if (!check.Ok)
            {
                findings.Add(new Finding(Severity.Failure, "Blender import", hero.Id, $"{hero.Name}: {FailureKinds.Describe(FailureKind.BlenderImport)}: {string.Join("; ", check.Problems)}"));
            }

            foreach (var warning in check.Warnings)
            {
                findings.Add(new Finding(Severity.Warning, "Weapon position", hero.Id, $"{hero.Name}: {warning}."));
            }

            var old = baseline?.Heroes.GetValueOrDefault(hero.Id);
            if (check.WeaponToHand is { } distance && distance > WeaponToHandM)
            {
                // Accepted once (a weapon that floats by design) means reported again only when it moves further away.
                var accepted = old?.WeaponToHandM is { } before && distance <= before + WeaponDriftM;
                findings.Add(new Finding(accepted ? Severity.Note : Severity.Warning, "Weapon position", hero.Id,
                    $"{hero.Name}: the nearest weapon part is {distance:0.00} m from a hand in the start clip{(accepted ? $" ({old!.WeaponToHandM:0.00} m in the baseline)" : "")}."));
            }

            if (old?.HeightM is { } oldHeight && check.Height is { } height && Math.Abs(height - oldHeight) > oldHeight * HeightChangeThreshold)
            {
                findings.Add(new Finding(Severity.Warning, "Height changed", hero.Id, $"{hero.Name}: {oldHeight:0.00} m -> {height:0.00} m in the start clip."));
            }
        }
    }

    /// <summary>0 clean, 1 warnings, 2 failures, as the doctor command exits.</summary>
    public static int ExitCode(IEnumerable<Finding> findings) =>
        findings.Max(static f => (int?)f.Severity) switch
        {
            (int)Severity.Failure => 2,
            (int)Severity.Warning => 1,
            _ => 0,
        };

    /// <summary>Override counts as High: someone checked it by hand.</summary>
    private static int Rank(WeaponConfidence confidence) => confidence switch
    {
        WeaponConfidence.NotFound => 0,
        WeaponConfidence.Medium => 1,
        _ => 2,
    };

    private static string Describe(string weapon, WeaponConfidence confidence) =>
        weapon.Length > 0 ? $"{weapon} ({confidence.ToString().ToLowerInvariant()})" : $"none ({confidence.ToString().ToLowerInvariant()})";
}
