using System.Numerics;

namespace DeadlockTools.Core.Weapons;

/// <summary>How far one section climbs from the A pose to the stance the hero plays in, compared with the hero's body.</summary>
/// <param name="Rise">In shares of the hero's height: 0.5 means half the hero's height upwards.</param>
public sealed record SectionRise(string Mesh, string Material, double Rise);

/// <summary>
/// Finds the things a hero carries besides the weapon: Abrams's book, Harrow's bag, Mina's umbrella. The game leaves
/// them at the feet in the A pose and only its animations put them in the hero's hands, so they give themselves away by
/// how far they climb from that pose to the hero's stance. Body and clothes stay close to where they were.
/// overrides.json can force the answer.
/// </summary>
public static class HeldItems
{
    /// <summary>In build 6965 the held items climb 0.34 of the hero's height or more, and everything else 0.20 or less.</summary>
    public const double Threshold = 0.27;

    /// <param name="aPose">Where each bone is in the A pose, by bone index, in the model's space (Z is up).</param>
    /// <param name="stance">The same bones in the first frame of the hero's start clip.</param>
    public static List<SectionRise> Rises(IReadOnlyList<MeshWeights> meshes, IReadOnlyList<Vector3> aPose, IReadOnlyList<Vector3> stance)
    {
        var used = meshes.SelectMany(static m => m.Sections).SelectMany(static s => s.WeightByBone)
            .Where(kv => kv.Value > 0 && kv.Key >= 0 && kv.Key < aPose.Count && kv.Key < stance.Count)
            .ToList();
        if (used.Count == 0)
        {
            return [];
        }

        var height = used.Max(kv => aPose[kv.Key].Z) - used.Min(kv => aPose[kv.Key].Z);
        if (!(height > 0))
        {
            return [];
        }

        // A hero crouches or floats in the stance, so what counts is the way compared with most of the body. It also keeps
        // Krill, who climbs out of the ground with his seat on Mo, from passing for something Mo holds.
        var body = WeightedMedian(used.Select(kv => (Climb(kv.Key), kv.Value)));
        var result = new List<SectionRise>();
        foreach (var mesh in meshes)
        {
            foreach (var section in mesh.Sections)
            {
                var weights = section.WeightByBone.Where(kv => kv.Value > 0 && kv.Key >= 0 && kv.Key < aPose.Count && kv.Key < stance.Count).ToList();
                var total = weights.Sum(static kv => kv.Value);
                if (total > 0)
                {
                    result.Add(new SectionRise(mesh.MeshName, section.Material, (weights.Sum(kv => Climb(kv.Key) * kv.Value) / total - body) / height));
                }
            }
        }

        return result;

        double Climb(int bone) => stance[bone].Z - aPose[bone].Z;
    }

    /// <summary>The parts that climb, without the weapon's own: a whole mesh when all of it does, otherwise its sections.</summary>
    /// <param name="overrideParts">From overrides.json. Null: detect. Empty: the hero holds nothing besides the weapon.</param>
    public static List<WeaponPart> Find(
        IReadOnlyList<MeshWeights> meshes, IReadOnlyList<WeaponPart> weapon, IReadOnlyList<SectionRise> rises, IReadOnlyList<string>? overrideParts = null)
    {
        if (overrideParts is not null)
        {
            return [.. overrideParts.Select(WeaponPart.Parse)];
        }

        var parts = new List<WeaponPart>();
        foreach (var mesh in meshes)
        {
            var climbing = mesh.Sections.Select(static s => s.Material).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(material => !weapon.Any(w => IsSame(w.Mesh, mesh.MeshName) && (w.Material is null || IsSame(w.Material, material)))
                    && rises.Any(r => IsSame(r.Mesh, mesh.MeshName) && IsSame(r.Material, material) && r.Rise >= Threshold))
                .ToList();
            if (climbing.Count > 0 && mesh.Sections.All(s => climbing.Contains(s.Material, StringComparer.OrdinalIgnoreCase)))
            {
                parts.Add(new WeaponPart(mesh.MeshName, null));
            }
            else
            {
                parts.AddRange(climbing.Select(material => new WeaponPart(mesh.MeshName, material)));
            }
        }

        return parts;
    }

    private static bool IsSame(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static double WeightedMedian(IEnumerable<(double Value, double Weight)> values)
    {
        var sorted = values.OrderBy(static v => v.Value).ToList();
        var half = sorted.Sum(static v => v.Weight) / 2;
        var sum = 0.0;
        foreach (var (value, weight) in sorted)
        {
            sum += weight;
            if (sum >= half)
            {
                return value;
            }
        }

        return 0;
    }
}
