using System.Text.RegularExpressions;
using DeadlockTools.Core.Heroes;

namespace DeadlockTools.Core.Props;

/// <summary>Whose a model is, and what is left of its file name without the hero's.</summary>
/// <param name="Hero">The name players see, e.g. <c>Paige</c>.</param>
/// <param name="Rest">E.g. <c>dragon_fullbody</c>. Empty when the file is named after the hero alone: another model of the hero.</param>
public sealed record HeroOwner(string Hero, string Rest);

/// <summary>
/// Says which hero an ability model, summon, weapon or older hero model belongs to. The game has no list of these, but it
/// names their files after the hero: by the hero's ID (<c>hero_bookworm</c>), by the file name of the hero's model
/// (<c>mcginnis</c>), or by the name players see (<c>calico_clawball_bomb</c>).
/// </summary>
public sealed partial class HeroOwners
{
    private readonly List<Alias> aliases;
    private readonly HashSet<string> heroModels;

    public HeroOwners(IReadOnlyCollection<HeroSummary> heroes)
    {
        heroModels = heroes.Select(static h => h.ModelPath).OfType<string>().Select(PropRules.IdOf).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Records in development borrow each other's models: a model is named after the hero it was made for only when
        // one record uses it, or one released record does.
        var named = heroes.Where(static h => h.NameIsLocalized).ToList();
        var byModel = named.Where(static h => h.ModelPath is not null).GroupBy(static h => PropRules.IdOf(h.ModelPath!), StringComparer.OrdinalIgnoreCase)
            .Select(static g => (Model: g.Key, Users: g.Count() == 1 ? g.ToList() : g.Where(static h => h.IsReleased).ToList()))
            .Where(static g => g.Users.Count == 1)
            .Select(static g => new Alias(Version().Replace(g.Model.Split('/')[^1].ToLowerInvariant(), ""), g.Users[0], IdOnly: false));
        var byName = named.Select(static h => new Alias(Slug(h.Name), h, IdOnly: false));
        var byId = named.Where(static h => h.Id.StartsWith(HeroRules.IdPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(static h => new Alias(HeroRules.Word(h.Id), h, IdOnly: true));

        aliases = [.. byModel.Concat(byName).Concat(byId)
            .Where(static a => a.Words.Length > 0)
            .GroupBy(static a => a.Words, StringComparer.Ordinal)
            .Select(static g => g.OrderBy(static a => a.IdOnly).ThenByDescending(static a => a.Hero.IsReleased).First())
            // grey_talon before grey: the longest name that fits is the right one.
            .OrderByDescending(static a => a.Words.Length)];
    }

    /// <summary>Whether the model is one a hero record names, so it is on the heroes' own page.</summary>
    public bool IsHeroModel(string modelPath) => heroModels.Contains(PropRules.IdOf(modelPath));

    /// <summary>The hero a model is named after, or null.</summary>
    public HeroOwner? Of(string modelPath)
    {
        var parts = PropRules.IdOf(modelPath).ToLowerInvariant().Split('/');
        var owner = PropRules.IsHeroFolder(parts[0])
            ? parts.Skip(1).Select(p => Leading(p, idToo: true)).FirstOrDefault(static h => h is not null)
              ?? parts.Skip(1).Select(Inside).FirstOrDefault(static h => h is not null)
            // Outside the hero folders an ID alone proves nothing: ghost_pigeon is not Lady Geist's, whose ID is hero_ghost.
            : Leading(parts[^1], idToo: false);
        return owner is null ? null : new HeroOwner(owner.Name, WithoutHero(parts[^1], owner));
    }

    /// <summary>The hero a folder is named after, or null. The game writes <c>mokrill</c> for Mo &amp; Krill in some places.</summary>
    public HeroSummary? OfFolder(string folder)
    {
        var name = folder.ToLowerInvariant();
        return (aliases.FirstOrDefault(a => a.Words == name)
            ?? aliases.FirstOrDefault(a => a.Words.Replace("_", "", StringComparison.Ordinal) == name))?.Hero;
    }

    private HeroSummary? Leading(string fileName, bool idToo) =>
        aliases.FirstOrDefault(a => (idToo || !a.IdOnly) && $"{fileName}_".StartsWith($"{a.Words}_", StringComparison.Ordinal))?.Hero;

    private HeroSummary? Inside(string fileName) =>
        aliases.FirstOrDefault(a => $"_{fileName}_".Contains($"_{a.Words}_", StringComparison.Ordinal))?.Hero;

    private string WithoutHero(string fileName, HeroSummary hero)
    {
        var name = $"_{fileName}_";
        foreach (var alias in aliases.Where(a => a.Hero == hero))
        {
            var at = name.IndexOf($"_{alias.Words}_", StringComparison.Ordinal);
            if (at >= 0)
            {
                name = name.Remove(at, alias.Words.Length + 1);
                break;
            }
        }

        // The game marks models its effects use with "fx" and "model"; neither says what the thing is, unless nothing else does.
        var words = name.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var telling = words.Where(static w => w is not ("fx" or "model")).ToArray();
        return string.Join('_', telling.Length > 0 ? telling : words);
    }

    private static string Slug(string name)
    {
        var slug = NotAWord().Replace(name.ToLowerInvariant(), "_").Trim('_');
        return slug.StartsWith("the_", StringComparison.Ordinal) ? slug["the_".Length..] : slug;
    }

    private sealed record Alias(string Words, HeroSummary Hero, bool IdOnly);

    [GeneratedRegex(@"(?:_v\d+|_wip)+$")]
    private static partial Regex Version();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NotAWord();
}
