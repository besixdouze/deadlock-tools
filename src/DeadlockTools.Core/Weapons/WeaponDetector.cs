using System.Text.RegularExpressions;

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

/// <summary>A named attachment point of the model and the bones it follows, as the model file stores it.</summary>
public sealed record AttachmentRef(string Name, IReadOnlyList<string> Bones);

/// <summary>
/// One draw call of a mesh: the part that uses one material, which the glTF exporter writes as one primitive.
/// </summary>
/// <param name="WeightByBone">Summed skin weight per model bone index. Empty when the section has no skin weights.</param>
public sealed record SectionWeights(string Material, int VertexCount, IReadOnlyDictionary<int, double> WeightByBone);

/// <summary>Per-mesh input: its sections, plus body-group names that can hint at a weapon.</summary>
public sealed record MeshWeights(int MeshIndex, string MeshName, IReadOnlyList<SectionWeights> Sections, IReadOnlyList<string> BodyGroupNames);

/// <summary>The verdict for one section.</summary>
/// <param name="Score">Share of the section's skin weight on weapon bones, 0 to 1.</param>
/// <param name="TopBones">Bones carrying most of the section's weight, heaviest first.</param>
public sealed record SectionScore(int MeshIndex, string MeshName, string Material, int VertexCount, double Score, WeaponConfidence Confidence, IReadOnlyList<string> TopBones, string Reason);

/// <summary>A piece of the weapon: a whole mesh (<see cref="Material"/> null) or one material section of a mesh.</summary>
public sealed record WeaponPart(string Mesh, string? Material)
{
    /// <summary>overrides.json spelling: <c>mesh</c> or <c>mesh:material</c>.</summary>
    public override string ToString() => Material is null ? Mesh : $"{Mesh}:{Material}";

    /// <summary>Whether a section of the model belongs to this part. Materials go by file name, without folder and extension.</summary>
    public bool Has(string mesh, string? material) =>
        Mesh.Equals(mesh, StringComparison.OrdinalIgnoreCase) && (Material is null || Material.Equals(System.IO.Path.GetFileNameWithoutExtension(material), StringComparison.OrdinalIgnoreCase));

    public static WeaponPart Parse(string text)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? new WeaponPart(text, null) : new WeaponPart(text[..colon], text[(colon + 1)..]);
    }
}

/// <summary>Where a weapon bone set came from, for the explanation.</summary>
public sealed record WeaponBoneSource(string Root, string Why);

public sealed record WeaponResult(
    IReadOnlyList<WeaponPart> Parts,
    IReadOnlyList<string> Bones,
    WeaponConfidence Confidence,
    IReadOnlyList<SectionScore> Sections,
    IReadOnlyList<WeaponBoneSource> BoneSources,
    string Explanation)
{
    /// <summary>The result for something that has no weapon to look for.</summary>
    public static WeaponResult None(string why) => new([], [], WeaponConfidence.NotFound, [], [], why);

    /// <summary>Meshes that hold at least one weapon part.</summary>
    public IReadOnlyList<string> Meshes => [.. Parts.Select(static p => p.Mesh).Distinct(StringComparer.OrdinalIgnoreCase)];
}

/// <summary>
/// Finds the weapon inside a hero model from skin weights. A weapon can be a whole mesh (Haze's guns) or one material
/// section of a larger mesh (Mina's gun inside her body mesh). Weapon bones come from two sources in the model file:
/// bones named weapon or gun, and the bones the model's muzzle attachments hang from. Never guesses silently:
/// anything below Medium is reported as not found with the reason, and overrides.json can force the answer.
/// </summary>
public static partial class WeaponDetector
{
    public const double HighThreshold = 0.5;

    private static readonly HashSet<string> BoneTokens = ["weapon", "gun"];
    private static readonly HashSet<string> HintTokens = ["gun", "guns", "weapon", "rifle", "pistol", "bow", "sword", "shortsword", "blade", "katana"];

    public static WeaponResult Detect(IReadOnlyList<BoneRef> bones, IReadOnlyList<MeshWeights> meshes, IReadOnlyList<AttachmentRef>? attachments = null, IReadOnlyList<string>? overrideParts = null)
    {
        var sources = new List<WeaponBoneSource>();
        var weaponBones = FindWeaponBones(bones, attachments ?? [], sources);
        var scores = meshes.SelectMany(m => m.Sections.Select(s => Score(m, s, bones, weaponBones))).ToList();

        if (overrideParts is { Count: 0 })
        {
            return new WeaponResult([], [], WeaponConfidence.Override, scores, sources, "overrides.json says this hero has no weapon mesh.");
        }

        if (overrideParts is { Count: > 0 })
        {
            var parts = overrideParts.Select(WeaponPart.Parse).ToList();
            var missing = parts.Where(p => !scores.Any(s => Matches(p, s))).ToList();
            var explanation = missing.Count == 0
                ? "Set by overrides.json."
                : $"Set by overrides.json, but the model has no {string.Join(", ", missing)}.";
            return new WeaponResult(parts, BonesOf(scores.Where(s => parts.Any(p => Matches(p, s))), meshes, bones, weaponBones),
                WeaponConfidence.Override, scores, sources, explanation);
        }

        var found = scores.Where(static s => s.Confidence != WeaponConfidence.NotFound).ToList();
        if (found.Count == 0)
        {
            return new WeaponResult([], [], WeaponConfidence.NotFound, scores, sources, NotFoundReason(bones, weaponBones, attachments ?? [], scores));
        }

        var confidence = found.Any(static s => s.Confidence == WeaponConfidence.High) ? WeaponConfidence.High : WeaponConfidence.Medium;
        var chosen = found.Where(s => s.Confidence == confidence).ToList();

        return new WeaponResult(ToParts(chosen, scores), BonesOf(chosen, meshes, bones, weaponBones), confidence, scores, sources,
            string.Join(" ", chosen.Select(static s => $"{s.MeshName}:{s.Material}: {s.Reason}")));
    }

    /// <summary>
    /// Weapon bones and their descendants: bones whose name has a weapon or gun token, and the bone chains that muzzle
    /// attachments hang from, climbed up to the limb they are held by. IK and target helpers are left out.
    /// </summary>
    public static HashSet<int> FindWeaponBones(IReadOnlyList<BoneRef> bones, IReadOnlyList<AttachmentRef> attachments, List<WeaponBoneSource>? sources = null)
    {
        var children = ChildrenOf(bones);
        var roots = new List<int>();

        for (var i = 0; i < bones.Count; i++)
        {
            if (!IsHelper(bones[i].Name) && IsWeaponBoneName(bones[i].Name) && !HasWeaponAncestor(i))
            {
                roots.Add(i);
                sources?.Add(new WeaponBoneSource(bones[i].Name, "its name says weapon or gun"));
            }
        }

        foreach (var attachment in attachments.Where(static a => NameTokens(a.Name).Contains("muzzle")))
        {
            foreach (var boneName in attachment.Bones)
            {
                var start = IndexOf(bones, boneName);
                if (start < 0 || IsSided(bones[start].Name) || bones[start].Parent < 0)
                {
                    // On a hand or another limb (the hero shoots from the hand), or on a root: no weapon chain here.
                    continue;
                }

                var top = start;
                while (bones[top].Parent is var parent and >= 0
                       && bones[parent].Parent >= 0
                       && !IsSided(bones[parent].Name)
                       && !children[parent].Any(c => IsSided(bones[c].Name) && !IsHelper(bones[c].Name)))
                {
                    top = parent;
                }

                if (!roots.Contains(top))
                {
                    roots.Add(top);
                    sources?.Add(new WeaponBoneSource(bones[top].Name,
                        top == start ? $"the {attachment.Name} attachment sits on it" : $"the {attachment.Name} attachment hangs from it ({boneName})"));
                }
            }
        }

        var result = new HashSet<int>();
        foreach (var root in roots)
        {
            AddSubtree(root);
        }

        return result;

        void AddSubtree(int bone)
        {
            if (IsHelper(bones[bone].Name) || !result.Add(bone))
            {
                return;
            }

            foreach (var child in children[bone])
            {
                AddSubtree(child);
            }
        }

        bool HasWeaponAncestor(int bone)
        {
            for (var p = bones[bone].Parent; p >= 0; p = bones[p].Parent)
            {
                if (!IsHelper(bones[p].Name) && IsWeaponBoneName(bones[p].Name))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public static bool IsWeaponBoneName(string name) => NameTokens(name).Any(BoneTokens.Contains);

    /// <summary>Whether a mesh or material name says that it is a weapon.</summary>
    public static bool SaysWeapon(string name) => NameTokens(name).Any(HintTokens.Contains);

    /// <summary>Weapon-adjacent bones that drive hands or IK rather than carry the gun.</summary>
    public static bool IsHelper(string name) =>
        name.EndsWith("_IKTARGET", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("weaponHand", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("weapon_target", StringComparison.OrdinalIgnoreCase)
        || name.Contains("_target_", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Hier_", StringComparison.Ordinal);

    /// <summary>A left or right body bone, such as <c>hand_R</c> or <c>finger_index_end_L</c>.</summary>
    public static bool IsSided(string name) => NameTokens(name).Any(static t => t is "l" or "r" or "left" or "right");

    /// <summary>
    /// Lower-case tokens split on '_', '.', '/', '-', spaces and camelCase humps, so "haze_gun_l" and "gunMain_0"
    /// both yield "gun". A file path is reduced to its file name first.
    /// </summary>
    public static IEnumerable<string> NameTokens(string name)
    {
        var leaf = name.Contains('/') || name.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(name)
            : name;
        return CamelHump().Replace(leaf, "$1_$2")
            .ToLowerInvariant()
            .Split(['_', '.', '/', '-', ' ', '$'], StringSplitOptions.RemoveEmptyEntries);
    }

    [GeneratedRegex("([a-z0-9])([A-Z])")]
    private static partial Regex CamelHump();

    private static SectionScore Score(MeshWeights mesh, SectionWeights section, IReadOnlyList<BoneRef> bones, HashSet<int> weaponBones)
    {
        var total = section.WeightByBone.Values.Sum();
        var top = section.WeightByBone.OrderByDescending(static kv => kv.Value).Take(3)
            .Select(kv => kv.Key >= 0 && kv.Key < bones.Count ? bones[kv.Key].Name : $"#{kv.Key}")
            .ToList();

        if (total <= 0)
        {
            return new SectionScore(mesh.MeshIndex, mesh.MeshName, section.Material, section.VertexCount, 0, WeaponConfidence.NotFound, top,
                "it has no skin weights, so it does not follow any bone.");
        }

        var onWeapon = section.WeightByBone.Where(kv => weaponBones.Contains(kv.Key)).Sum(static kv => kv.Value);
        var score = onWeapon / total;

        if (score >= HighThreshold)
        {
            return new SectionScore(mesh.MeshIndex, mesh.MeshName, section.Material, section.VertexCount, score, WeaponConfidence.High, top,
                $"{score:P0} of its skin weight is on weapon bones ({string.Join(", ", top)}).");
        }

        var hint = new[] { mesh.MeshName, section.Material }.Concat(mesh.BodyGroupNames)
            .FirstOrDefault(static name => NameTokens(name).Any(HintTokens.Contains));

        return hint is not null
            ? new SectionScore(mesh.MeshIndex, mesh.MeshName, section.Material, section.VertexCount, score, WeaponConfidence.Medium, top,
                $"only {score:P0} of its skin weight is on weapon bones, but \"{hint}\" names a weapon.")
            : new SectionScore(mesh.MeshIndex, mesh.MeshName, section.Material, section.VertexCount, score, WeaponConfidence.NotFound, top,
                $"{score:P0} of its skin weight is on weapon bones.");
    }

    /// <summary>Whole meshes when every section of the mesh was chosen, otherwise the chosen sections.</summary>
    private static List<WeaponPart> ToParts(List<SectionScore> chosen, List<SectionScore> all)
    {
        var parts = new List<WeaponPart>();
        foreach (var mesh in chosen.GroupBy(static s => (s.MeshIndex, s.MeshName)))
        {
            var sectionsOfMesh = all.Count(s => s.MeshIndex == mesh.Key.MeshIndex && s.MeshName == mesh.Key.MeshName);
            if (mesh.Count() == sectionsOfMesh)
            {
                parts.Add(new WeaponPart(mesh.Key.MeshName, null));
            }
            else
            {
                parts.AddRange(mesh.Select(static s => s.Material).Distinct(StringComparer.OrdinalIgnoreCase).Select(m => new WeaponPart(mesh.Key.MeshName, m)));
            }
        }

        return parts;
    }

    private static bool Matches(WeaponPart part, SectionScore section) =>
        part.Mesh.Equals(section.MeshName, StringComparison.OrdinalIgnoreCase)
        && (part.Material is null || part.Material.Equals(section.Material, StringComparison.OrdinalIgnoreCase));

    private static List<string> BonesOf(IEnumerable<SectionScore> chosen, IReadOnlyList<MeshWeights> meshes, IReadOnlyList<BoneRef> bones, HashSet<int> weaponBones)
    {
        var keys = chosen.Select(static s => (s.MeshIndex, s.MeshName, s.Material)).ToHashSet();
        return meshes.SelectMany(m => m.Sections.Where(s => keys.Contains((m.MeshIndex, m.MeshName, s.Material))))
            .SelectMany(static s => s.WeightByBone)
            .Where(kv => weaponBones.Contains(kv.Key) && kv.Value > 0)
            .GroupBy(static kv => kv.Key)
            .OrderByDescending(static g => g.Sum(static kv => kv.Value))
            .Select(g => bones[g.Key].Name)
            .ToList();
    }

    private static string NotFoundReason(IReadOnlyList<BoneRef> bones, HashSet<int> weaponBones, IReadOnlyList<AttachmentRef> attachments, List<SectionScore> scores)
    {
        var muzzles = attachments.Where(static a => NameTokens(a.Name).Contains("muzzle"))
            .SelectMany(static a => a.Bones).Where(static b => b.Length > 0).Distinct().ToList();
        var muzzleText = muzzles.Count > 0 ? $" The muzzle attachments sit on {string.Join(", ", muzzles)}." : " The model has no muzzle attachment.";

        if (weaponBones.Count == 0)
        {
            return "No bone is named weapon or gun, no muzzle attachment hangs from a separate bone chain, and no mesh or material name hints at a weapon." + muzzleText;
        }

        var unskinned = scores.Count(static s => s.VertexCount > 0 && s.TopBones.Count == 0);
        return $"Weapon bones exist ({string.Join(", ", weaponBones.Take(4).Select(i => bones[i].Name))}{(weaponBones.Count > 4 ? ", ..." : "")}), but no section is mostly skinned to them and no mesh or material name hints at a weapon. The weapon may be a separate model the game attaches, or the hero may have none." + muzzleText
            + (unskinned > 0 ? $" {unskinned} section(s) have no skin weights." : "");
    }

    private static List<int>[] ChildrenOf(IReadOnlyList<BoneRef> bones)
    {
        var children = new List<int>[bones.Count];
        for (var i = 0; i < bones.Count; i++)
        {
            children[i] = [];
        }

        for (var i = 0; i < bones.Count; i++)
        {
            if (bones[i].Parent >= 0 && bones[i].Parent < bones.Count)
            {
                children[bones[i].Parent].Add(i);
            }
        }

        return children;
    }

    private static int IndexOf(IReadOnlyList<BoneRef> bones, string name)
    {
        for (var i = 0; i < bones.Count; i++)
        {
            if (bones[i].Name.Equals(name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
