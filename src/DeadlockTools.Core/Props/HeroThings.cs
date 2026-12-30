using System.Text.Json;
using System.Text.RegularExpressions;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Weapons;

namespace DeadlockTools.Core.Props;

/// <summary>Something a hero carries, as parts of the hero's own model: a gun, Mina's umbrella, Abrams's book.</summary>
/// <param name="Key">What tells it apart in the prop's ID, e.g. <c>weapon</c> or <c>umbrella</c>.</param>
/// <param name="Name">What the list calls it after the hero's name, e.g. <c>Weapon</c> or <c>Umbrella</c>.</param>
/// <param name="Parts">Never two choices of one body group: they would lie on top of each other.</param>
public sealed record HeroThing(string Key, string Name, IReadOnlyList<WeaponPart> Parts);

/// <summary>
/// Sorts what a hero carries into things to offer one by one. Most weapons are not models of their own but meshes, or
/// sections of a mesh, in the hero's model. What they are called comes from the names the game gave those.
/// </summary>
public static partial class HeroThings
{
    public const string WeaponKey = "weapon";

    /// <summary>Raise this when the rules below change, so the index works them out again.</summary>
    private const int Rules = 1;

    /// <summary>Words that do not say what a thing is, unless they are all there is.</summary>
    private static readonly HashSet<string> Empty = new(["model", "mesh", "weapon", "gun"], StringComparer.Ordinal);

    public static IReadOnlyList<HeroThing> Of(HeroDetail hero)
    {
        var things = new List<HeroThing>();
        if (WithoutAlternatives(hero.Weapon.Parts, hero.Meshes) is { Count: > 0 } weapon)
        {
            things.Add(new HeroThing(WeaponKey, "Weapon", weapon));
        }

        var heroWords = HeroWords(hero.Hero);
        var held = new List<(string Name, IReadOnlyList<WeaponPart> Parts)>();
        foreach (var group in Alike([.. hero.HeldItems, .. NamedAfterWeapons(hero)], hero.Meshes))
        {
            var parts = WithoutAlternatives(group, hero.Meshes);
            // Something the hero hides and has several shapes for, such as Solomon's spare chess piece, is no thing of its own.
            if (parts.Count > 0 && (parts.Count == group.Count || parts.Any(p => hero.Meshes.Any(m => m.VisibleByDefault && Same(m.Name, p.Mesh)))))
            {
                held.Add((NameOf(parts, heroWords), parts));
            }
        }

        foreach (var named in held.GroupBy(static h => h.Name))
        {
            // Rat King's three rats: copies of one thing get a number each.
            var copies = named.ToList();
            things.AddRange(copies.Select((h, i) => (Name: copies.Count == 1 ? h.Name : $"{h.Name} {i + 1}", h.Parts))
                .Select(static h => new HeroThing(h.Name.ToLowerInvariant().Replace(' ', '_'), h.Name, h.Parts)));
        }

        return things;
    }

    /// <summary>
    /// Parts the hero wears whose names say weapon although no weapon bone moves them: Yamato's sheathed sword,
    /// Venator's crossbow, Grey Talon's quiver.
    /// </summary>
    private static IEnumerable<WeaponPart> NamedAfterWeapons(HeroDetail hero)
    {
        foreach (var section in hero.Weapon.Sections.Where(static s => s.Confidence == WeaponConfidence.Medium && (WeaponDetector.SaysWeapon(s.MeshName) || WeaponDetector.SaysWeapon(s.Material))))
        {
            var mesh = hero.Meshes.FirstOrDefault(m => Same(m.Name, section.MeshName));
            if (mesh is { VisibleByDefault: true } && !hero.Weapon.Parts.Concat(hero.HeldItems).Any(p => p.Has(section.MeshName, section.Material)))
            {
                yield return new WeaponPart(mesh.Name, mesh.Materials.Count == 1 ? null : section.Material);
            }
        }
    }

    /// <summary>
    /// What to show of the parts at once: what the hero shows, and hidden ones that replace none of it. Rat King's belt is
    /// in the model once full and once for every number of rounds left; Bebop's gun only comes out when he fires.
    /// </summary>
    internal static List<WeaponPart> WithoutAlternatives(IReadOnlyList<WeaponPart> parts, IReadOnlyList<MeshSummary> meshes)
    {
        var found = parts.Select(p => (Part: p, Mesh: meshes.FirstOrDefault(m => Same(m.Name, p.Mesh)))).Where(static x => x.Mesh is not null).ToList();
        var chosen = new List<(WeaponPart Part, MeshSummary Mesh)>();
        foreach (var (part, mesh) in found.OrderByDescending(static x => x.Mesh!.VisibleByDefault))
        {
            if (mesh!.VisibleByDefault || chosen.All(c => c.Mesh == mesh || !Groups(c.Mesh).Overlaps(Groups(mesh))))
            {
                chosen.Add((part, mesh));
            }
        }

        return [.. chosen.Select(static c => c.Part)];

        // "weapon_@0_#&ammo_full" is choice 0 of the group "weapon".
        static HashSet<string> Groups(MeshSummary mesh) => new(mesh.BodyGroupChoices.Where(static g => g.Contains("_@", StringComparison.Ordinal))
            .Select(static g => g[..g.IndexOf("_@", StringComparison.Ordinal)]), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Parts that belong together: of one mesh, or painted with one material.</summary>
    private static List<List<WeaponPart>> Alike(IReadOnlyList<WeaponPart> parts, IReadOnlyList<MeshSummary> meshes)
    {
        var groups = new List<List<WeaponPart>>();
        foreach (var part in parts)
        {
            var near = groups.Where(g => g.Any(p => Same(p.Mesh, part.Mesh) || Materials(p).Overlaps(Materials(part)))).ToList();
            var joined = near.SelectMany(static g => g).Append(part).ToList();
            groups.RemoveAll(near.Contains);
            groups.Add(joined);
        }

        return groups;

        HashSet<string> Materials(WeaponPart part) => part.Material is { } only
            ? [only.ToLowerInvariant()]
            : [.. meshes.Where(m => Same(m.Name, part.Mesh)).SelectMany(static m => m.Materials).Select(static m => Path.GetFileNameWithoutExtension(m).ToLowerInvariant())];
    }

    /// <summary>The words all parts have in common, or each part's own.</summary>
    internal static string NameOf(IReadOnlyList<WeaponPart> parts, IReadOnlySet<string> heroWords)
    {
        var names = parts.Select(static p => p.Material ?? p.Mesh).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var words = names.Select(n => Telling(n, heroWords)).ToList();
        var shared = words[0].Where(w => words.All(other => other.Contains(w))).ToList();
        if (shared.Count == 0)
        {
            // clip_inquiver and quiverclips_static have no word in common, but both say quiver.
            return SharedLetters([.. words.Select(static w => string.Join(' ', w))]) is { } inside ? Title([inside]) : string.Join(" and ", words.Select(Title).Distinct(StringComparer.Ordinal));
        }

        return Title(shared);
    }

    /// <summary>The longest run of letters that all names have, when it is long enough to be a word.</summary>
    private static string? SharedLetters(List<string> names)
    {
        const int shortest = 5;
        for (var length = names[0].Length; length >= shortest; length--)
        {
            for (var start = 0; start + length <= names[0].Length; start++)
            {
                var run = names[0].Substring(start, length);
                if (run.All(char.IsLetter) && names.All(n => n.Contains(run, StringComparison.Ordinal)))
                {
                    return run;
                }
            }
        }

        return null;
    }

    private static List<string> Telling(string name, IReadOnlySet<string> heroWords)
    {
        var words = WeaponDetector.NameTokens(name).Select(static w => Digits().Replace(w, "")).Where(static w => w.Length > 1).ToList();
        var own = words.Where(w => !heroWords.Contains(w)).ToList();
        var telling = own.Where(static w => !Empty.Contains(w)).ToList();
        return telling.Count > 0 ? telling : own.Count > 0 ? own : words.Count > 0 ? words : [name];
    }

    /// <summary>What the game calls the hero in file names: by ID, by model, and as players know the hero.</summary>
    private static HashSet<string> HeroWords(HeroSummary hero) =>
        new(new[] { HeroRules.Word(hero.Id), PropRules.IdOf(hero.ModelPath ?? "").Split('/')[^1], hero.Name }.SelectMany(WeaponDetector.NameTokens), StringComparer.Ordinal);

    private static string Title(IEnumerable<string> words) => string.Join(' ', words.Select(static w => char.ToUpperInvariant(w[0]) + w[1..]));

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---- As the index keeps them

    private sealed record Stored(int Rules, IReadOnlyList<StoredThing> Things);

    private sealed record StoredThing(string Key, string Name, IReadOnlyList<string> Parts);

    public static string Store(IReadOnlyList<HeroThing> things) =>
        JsonSerializer.Serialize(new Stored(Rules, [.. things.Select(static t => new StoredThing(t.Key, t.Name, [.. t.Parts.Select(static p => p.ToString())]))]));

    /// <summary>Null when there is nothing yet, or when it was worked out by other rules: the hero has to be read again.</summary>
    public static IReadOnlyList<HeroThing>? Restore(string? stored)
    {
        try
        {
            return stored is not null && JsonSerializer.Deserialize<Stored>(stored) is { Rules: Rules, Things: { } things }
                ? [.. things.Select(static t => new HeroThing(t.Key, t.Name, [.. t.Parts.Select(WeaponPart.Parse)]))]
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
}
