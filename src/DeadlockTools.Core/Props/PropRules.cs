using System.Text.RegularExpressions;

namespace DeadlockTools.Core.Props;

/// <summary>
/// How props are grouped and named. The rules read the game's own records and paths; no prop is listed here, so what a
/// patch adds shows up by itself.
/// </summary>
public static partial class PropRules
{
    private const string ModelsFolder = "models/";

    private static readonly HashSet<string> MenuWords = new(["picker", "pickscreen", "ui", "bg"], StringComparer.Ordinal);

    private static readonly HashSet<string> WeaponWords = new(
        ["weapon", "gun", "rifle", "pistol", "shotgun", "bow", "crossbow", "sword", "shortsword", "dagger", "knife", "blade", "katana", "mace", "shield", "magazine", "bullet", "arrow", "grenade"], StringComparer.Ordinal);

    /// <summary>Between the ID of a hero's model and the thing cut out of it.</summary>
    private const char CutMark = '#';

    public static string IdOf(string modelPath)
    {
        var id = modelPath.StartsWith(ModelsFolder, StringComparison.OrdinalIgnoreCase) ? modelPath[ModelsFolder.Length..] : modelPath;
        var dot = id.LastIndexOf('.');
        return dot > id.LastIndexOf('/') ? id[..dot] : id;
    }

    /// <summary>The group of a record of the unit or item list, from the engine class it names and its own key.</summary>
    /// <param name="recordClass">The record's <c>_class</c>, e.g. <c>npc_trooper_neutral</c>. Empty when it has none.</param>
    public static PropKind KindOf(string recordClass, string recordKey)
    {
        var words = Words(recordClass.Length > 0 ? recordClass : recordKey);

        // The mid boss's class is npc_super_neutral: a boss, although it says neutral.
        if (words.Contains("boss") || words.Contains("super") || words.Contains("destroyable"))
        {
            return PropKind.TroopersAndBosses;
        }

        if (words.Contains("neutral"))
        {
            return words.Contains("hideout") && !words.Contains("sacrifice") ? PropKind.Other : PropKind.Creatures;
        }

        return words.Contains("trooper") || words.Contains("sentry") || words.Contains("escort") ? PropKind.TroopersAndBosses
            : words.Contains("breakable") ? PropKind.Breakables
            : words.Contains("pickup") || words.Contains("powerup") ? PropKind.Pickups
            : PropKind.Other;
    }

    public static bool IsHeroFolder(string folder) => folder.StartsWith("heroes", StringComparison.OrdinalIgnoreCase);

    private static bool IsEffectFolder(string folder) => folder.Equals("particle", StringComparison.OrdinalIgnoreCase);

    private static bool IsAbilityFolder(string folder) => folder.Equals("abilities", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A record of the unit or item list, moved to its hero: turrets, minions and leeches are listed there among the
    /// creatures and troopers. One the game itself gives a name keeps its name and group.
    /// </summary>
    public static PropRecord Listed(PropRecord record, HeroOwners owners)
    {
        var folder = IdOf(record.ModelPath).Split('/')[0];
        if (record.OfficialName is not null || owners.IsHeroModel(record.ModelPath) || !(IsEffectFolder(folder) || IsHeroFolder(folder) || IsAbilityFolder(folder)))
        {
            return record;
        }

        var owner = owners.Of(record.ModelPath);
        return owner is null && !IsAbilityFolder(folder) ? record : record with { Kind = HeroItemKind(record.ModelPath), Owner = owner };
    }

    /// <summary>A model no list names, sorted into its group, or null when it is not worth offering.</summary>
    /// <param name="modelIds">The IDs of all models of the game.</param>
    public static PropRecord? Unlisted(string modelPath, HeroOwners owners, IReadOnlySet<string> modelIds)
    {
        var id = IdOf(modelPath);
        var parts = id.Split('/');
        var folder = parts[0];
        var leaf = parts[^1];

        // The pieces a crate breaks into are named piece, piece1, piece_01 beside it.
        if (folder is "dev" or "editor" or "tools" || BreakPiece().IsMatch(leaf) || leaf is "null" or "error")
        {
            return null;
        }

        var effect = IsEffectFolder(folder);
        if (effect || IsHeroFolder(folder) || IsAbilityFolder(folder))
        {
            // Heroes have their own page. Pieces of a hero or a summon lie in a folder with its name, whatever they are
            // called, and the menus have theirs: feathers and papers that fly past on the screen where a hero is picked.
            if (owners.IsHeroModel(modelPath) || modelIds.Contains(string.Join('/', parts[..^1])) || parts.Any(static p => p.StartsWith('_') || Words(p).Overlaps(MenuWords)))
            {
                return null;
            }

            // Most effect meshes are shapes that only make sense inside their particle effect: swirls, tubes, dust. The
            // things among them are named after a hero.
            var owner = owners.Of(modelPath);
            var words = Words(leaf);
            var shape = effect ? owner is null || words.Contains("fx") : owner is null && (words.Contains("fx") || words.Contains("debug"));
            return shape ? null : new PropRecord(modelPath, HeroItemKind(modelPath), Owner: owner);
        }

        if (parts[..^1].Contains("weapons", StringComparer.OrdinalIgnoreCase))
        {
            // Drones and what they drop lie there too.
            return new PropRecord(modelPath, HeroItemKind(modelPath));
        }

        return new PropRecord(modelPath, folder is "architecture" or "railings" or "pipes" or "backdrop" ? PropKind.Buildings : PropKind.Scenery);
    }

    private static PropKind HeroItemKind(string modelPath) => Words(IdOf(modelPath).Split('/')[^1]).Overlaps(WeaponWords) ? PropKind.Weapons : PropKind.HeroItems;

    /// <summary>A thing a hero carries as a prop. Its ID is the hero model's with the thing behind it: <c>heroes_wip/vampirebat/vampirebat#umbrella</c>.</summary>
    /// <param name="weaponName">What the game calls the hero's weapon, or null.</param>
    public static PropSummary Carried(string heroId, string heroName, string modelPath, HeroThing thing, string? weaponName) =>
        new($"{IdOf(modelPath)}{CutMark}{thing.Key}", $"{heroName} {thing.Name}", NameIsOfficial: false, modelPath, PropKind.Weapons,
            new CutOut(heroId, heroName, thing.Parts, thing.Key == HeroThings.WeaponKey ? weaponName : null));

    /// <summary>The model and the thing an ID like <c>heroes_wip/vampirebat/vampirebat#umbrella</c> names, or null for a model of its own.</summary>
    public static (string ModelId, string Thing)? CutOutOf(string id)
    {
        var mark = id.LastIndexOf(CutMark);
        return mark > 0 && mark < id.Length - 1 ? (id[..mark], id[(mark + 1)..]) : null;
    }

    public static string Title(PropKind kind) => kind switch
    {
        PropKind.Weapons => "Weapons and held items",
        PropKind.TroopersAndBosses => "Troopers and bosses",
        PropKind.HeroItems => "Abilities and old models",
        PropKind.Breakables => "Boxes and breakables",
        PropKind.Buildings => "Building pieces",
        _ => kind.ToString(),
    };

    /// <summary>Whether a search word appears in what the list shows of a prop or in its path.</summary>
    public static bool Matches(PropSummary prop, string word) =>
        prop.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
        || prop.Id.Contains(word.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase)
        || Title(prop.Kind).Contains(word, StringComparison.OrdinalIgnoreCase)
        || (prop.CutOut is { } cut && (cut.GameName?.Contains(word, StringComparison.OrdinalIgnoreCase) == true || cut.Parts.Any(p => p.ToString().Contains(word, StringComparison.OrdinalIgnoreCase))));

    /// <summary>A file name made readable: <c>models/items/item_crate/item_crate.vmdl</c> becomes <c>Item Crate</c>.</summary>
    public static string TidyName(string modelPath) => Tidy(IdOf(modelPath).Split('/')[^1]);

    /// <summary><c>Barrel Mimic III</c> is the third rank of one creature, and the ranks share a model.</summary>
    public static string WithoutRank(string officialName) => Rank().Replace(officialName.Trim(), "");

    /// <summary>
    /// Gives every record a name no other one has, because the name is also the export folder's. Records that share an
    /// official name are told apart by what differs in their file names: <c>Crabbage Pot (small)</c> and <c>(large)</c>.
    /// Tidied file names that clash are told apart by their folder.
    /// </summary>
    /// <param name="carried">What heroes carry. These keep their names, so a model with the same one gets its folder added.</param>
    public static IReadOnlyList<PropSummary> Name(IEnumerable<PropRecord> records, IReadOnlyList<PropSummary>? carried = null)
    {
        carried ??= [];
        var taken = carried.Select(static c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var distinct = new Dictionary<string, PropRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in records)
        {
            // The first record of a model decides; a later one may only add the official name the first did not have.
            if (!distinct.TryAdd(record.ModelPath, record) && distinct[record.ModelPath] is { OfficialName: null } first && record.OfficialName is not null)
            {
                distinct[record.ModelPath] = first with { OfficialName = record.OfficialName };
            }
        }

        var named = new List<(PropRecord Record, string Name)>(distinct.Count);
        foreach (var group in distinct.Values.GroupBy(BaseName, StringComparer.OrdinalIgnoreCase))
        {
            var members = group.ToList();
            var differences = members.Count == 1 ? [""] : Differences([.. members.Select(static m => IdOf(m.ModelPath).Split('/')[^1])]);
            for (var i = 0; i < members.Count; i++)
            {
                named.Add((members[i], differences[i].Length > 0 ? $"{group.Key} ({differences[i]})" : group.Key));
            }
        }

        // What still clashes (the same file name in two folders) gets its folder, and past that its whole path.
        named = Separate(named, taken, static r => string.Join(' ', IdOf(r.ModelPath).Split('/')[..^1].TakeLast(1).Select(static f => f.Replace('_', ' '))));
        named = Separate(named, taken, static r => IdOf(r.ModelPath).Replace('/', ' '));

        return [.. named
            .Select(static n => new PropSummary(IdOf(n.Record.ModelPath), n.Name, n.Record.OfficialName is not null, n.Record.ModelPath, n.Record.Kind))
            .Concat(carried)
            .OrderBy(static p => p.Kind)
            .ThenBy(static p => p.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static List<(PropRecord Record, string Name)> Separate(List<(PropRecord Record, string Name)> named, IReadOnlySet<string> taken, Func<PropRecord, string> detail)
    {
        var clashing = named.GroupBy(static n => n.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 || taken.Contains(g.Key)).Select(static g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return clashing.Count == 0 ? named : [.. named.Select(n => clashing.Contains(n.Name) ? (n.Record, $"{(n.Record.Owner is null ? TidyName(n.Record.ModelPath) : BaseName(n.Record))} ({detail(n.Record)})") : n)];
    }

    private static string BaseName(PropRecord record) =>
        record.OfficialName is { } official ? WithoutRank(official)
        : record.Owner is not { } owner ? TidyName(record.ModelPath)
        : owner.Rest.Length > 0 ? $"{owner.Hero} {Tidy(owner.Rest)}"
        : $"{owner.Hero} (other model)";

    /// <summary>What is left of each file name once the words they all have are taken out.</summary>
    private static List<string> Differences(List<string> leaves)
    {
        var words = leaves.Select(static l => l.ToLowerInvariant().Split('_', StringSplitOptions.RemoveEmptyEntries)).ToList();
        var shared = words.Skip(1).Aggregate(words[0].ToHashSet(StringComparer.Ordinal), static (all, next) =>
        {
            all.IntersectWith(next);
            return all;
        });
        return [.. words.Select(w => string.Join(' ', w.Where(x => !shared.Contains(x))))];
    }

    private static string Tidy(string fileName)
    {
        var words = fileName.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var kept = words.Length > 1 ? words.Where(static w => !w.Equals("model", StringComparison.OrdinalIgnoreCase)).ToArray() : words;
        return string.Join(' ', (kept.Length > 0 ? kept : words).Select(static w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    private static HashSet<string> Words(string name) => new(name.ToLowerInvariant().Split('_', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    [GeneratedRegex(@"\s+(?:I|II|III|IV|V)$")]
    private static partial Regex Rank();

    [GeneratedRegex(@"^(?:.*_)?(?:piece|gib|debris)_?\d*[a-z]?$", RegexOptions.IgnoreCase)]
    private static partial Regex BreakPiece();
}
