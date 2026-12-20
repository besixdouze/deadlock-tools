namespace DeadlockTools.Core.Weapons;

public enum WeaponConfidence
{
    NotFound,
    Medium,
    High,
    /// <summary>Set by overrides.json, not detected.</summary>
    Override,
}

/// <summary>A bone as the detector needs it: name and parent index (-1 for a root).</summary>
public readonly record struct BoneRef(string Name, int Parent);

/// <summary>Per-mesh input: summed skin weight per model bone index, plus names that can hint at a weapon.</summary>
public sealed record MeshWeights(int MeshIndex, string MeshName, IReadOnlyDictionary<int, double> WeightByBone, IReadOnlyList<string> MaterialNames, IReadOnlyList<string> BodyGroupNames);

/// <param name="Score">Share of the mesh's total skin weight on weapon bones, 0 to 1.</param>
/// <param name="TopBones">Bones carrying most of the mesh's weight, heaviest first.</param>
public sealed record MeshWeaponScore(int MeshIndex, string MeshName, double Score, WeaponConfidence Confidence, IReadOnlyList<string> TopBones, string Reason);

public sealed record WeaponResult(
    IReadOnlyList<string> Meshes,
    IReadOnlyList<string> Bones,
    WeaponConfidence Confidence,
    IReadOnlyList<MeshWeaponScore> Scores,
    string Explanation);

/// <summary>
/// Finds the weapon meshes inside a hero model from skin weights. Never guesses silently: anything below
/// Medium is reported as not found, and overrides.json can force the answer.
/// </summary>
public static class WeaponDetector
{
    public const double HighThreshold = 0.5;

    private static readonly string[] HintTokens = ["gun", "guns", "weapon", "rifle", "pistol", "bow", "sword", "blade", "katana"];

    /// <summary>Bones named weapon, weapon_*, gun, gun_* and their children, without IK and target helpers.</summary>
    public static HashSet<int> FindWeaponBones(IReadOnlyList<BoneRef> bones)
    {
        var result = new HashSet<int>();

        for (var i = 0; i < bones.Count; i++)
        {
            if (IsHelper(bones[i].Name))
            {
                continue;
            }

            for (var current = i; current >= 0; current = bones[current].Parent)
            {
                if (IsHelper(bones[current].Name))
                {
                    break;
                }

                if (IsWeaponBoneName(bones[current].Name))
                {
                    result.Add(i);
                    break;
                }
            }
        }

        return result;
    }

    public static bool IsWeaponBoneName(string name) =>
        name.Equals("weapon", StringComparison.OrdinalIgnoreCase)
        || name.Equals("gun", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("gun_", StringComparison.OrdinalIgnoreCase);

    /// <summary>Weapon-adjacent bones that drive hands or IK rather than carry the gun.</summary>
    public static bool IsHelper(string name) =>
        name.EndsWith("_IKTARGET", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("weaponHand", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("weapon_target", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_target_", StringComparison.OrdinalIgnoreCase);

    public static WeaponResult Detect(IReadOnlyList<BoneRef> bones, IReadOnlyList<MeshWeights> meshes, IReadOnlyList<string>? overrideMeshes = null)
    {
        var weaponBones = FindWeaponBones(bones);
        var scores = meshes.Select(m => Score(m, bones, weaponBones)).ToList();

        if (overrideMeshes is { Count: > 0 })
        {
            var known = meshes.Select(static m => m.MeshName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = overrideMeshes.Where(m => !known.Contains(m)).ToList();
            var explanation = missing.Count == 0
                ? "Set by overrides.json."
                : $"Set by overrides.json, but the model has no mesh named {string.Join(", ", missing)}.";
            return new WeaponResult(overrideMeshes, BonesOf(overrideMeshes, meshes, bones, weaponBones), WeaponConfidence.Override, scores, explanation);
        }

        var best = scores.Where(static s => s.Confidence != WeaponConfidence.NotFound).ToList();
        if (best.Count == 0)
        {
            return new WeaponResult([], [], WeaponConfidence.NotFound, scores,
                weaponBones.Count == 0
                    ? "No bone named weapon, weapon_*, gun or gun_*, and no mesh name hints at a weapon."
                    : "Weapon bones exist, but no mesh is mostly skinned to them and no mesh name hints at a weapon.");
        }

        var confidence = best.Any(static s => s.Confidence == WeaponConfidence.High) ? WeaponConfidence.High : WeaponConfidence.Medium;
        var chosen = best.Where(s => s.Confidence == confidence).Select(static s => s.MeshName).ToList();

        return new WeaponResult(chosen, BonesOf(chosen, meshes, bones, weaponBones), confidence, scores,
            string.Join(" ", best.Where(s => s.Confidence == confidence).Select(static s => $"{s.MeshName}: {s.Reason}")));
    }

    private static MeshWeaponScore Score(MeshWeights mesh, IReadOnlyList<BoneRef> bones, HashSet<int> weaponBones)
    {
        var total = mesh.WeightByBone.Values.Sum();
        var onWeapon = mesh.WeightByBone.Where(kv => weaponBones.Contains(kv.Key)).Sum(static kv => kv.Value);
        var score = total > 0 ? onWeapon / total : 0;
        var top = mesh.WeightByBone.OrderByDescending(static kv => kv.Value).Take(3)
            .Select(kv => kv.Key >= 0 && kv.Key < bones.Count ? bones[kv.Key].Name : $"#{kv.Key}")
            .ToList();

        if (score >= HighThreshold)
        {
            return new MeshWeaponScore(mesh.MeshIndex, mesh.MeshName, score, WeaponConfidence.High, top,
                $"{score:P0} of its skin weight is on weapon bones ({string.Join(", ", top)}).");
        }

        var hint = new[] { mesh.MeshName }.Concat(mesh.MaterialNames).Concat(mesh.BodyGroupNames)
            .FirstOrDefault(static name => NameTokens(name).Any(t => HintTokens.Contains(t)));

        if (hint is not null)
        {
            return new MeshWeaponScore(mesh.MeshIndex, mesh.MeshName, score, WeaponConfidence.Medium, top,
                $"only {score:P0} of its skin weight is on weapon bones, but \"{hint}\" names a weapon.");
        }

        return new MeshWeaponScore(mesh.MeshIndex, mesh.MeshName, score, WeaponConfidence.NotFound, top,
            $"{score:P0} of its skin weight is on weapon bones.");
    }

    private static List<string> BonesOf(IReadOnlyList<string> meshNames, IReadOnlyList<MeshWeights> meshes, IReadOnlyList<BoneRef> bones, HashSet<int> weaponBones)
    {
        var names = meshNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return meshes.Where(m => names.Contains(m.MeshName))
            .SelectMany(static m => m.WeightByBone)
            .Where(kv => weaponBones.Contains(kv.Key) && kv.Value > 0)
            .GroupBy(static kv => kv.Key)
            .OrderByDescending(static g => g.Sum(static kv => kv.Value))
            .Select(g => bones[g.Key].Name)
            .ToList();
    }

    /// <summary>Lower-case tokens split on '_', '.', '/', '-' and spaces, so "haze_gun_l" yields "gun".</summary>
    public static IEnumerable<string> NameTokens(string name) =>
        Path.GetFileNameWithoutExtension(name).ToLowerInvariant()
            .Split(['_', '.', '/', '-', ' '], StringSplitOptions.RemoveEmptyEntries);
}
