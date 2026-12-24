using System.Text.RegularExpressions;

namespace DeadlockTools.Core.Props;

/// <summary>
/// How props are grouped and named. The rules read the game's own records and paths; no prop is listed here, so what a
/// patch adds shows up by itself.
/// </summary>
public static partial class PropRules
{
    private const string ModelsFolder = "models/";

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

    /// <summary>The group of a model no list names, or null when it is not worth offering.</summary>
    public static PropKind? KindOfUnlisted(string modelPath)
    {
        var parts = IdOf(modelPath).Split('/');
        var folder = parts[0];
        var leaf = parts[^1];

        // Heroes have their own page. Effect meshes only make sense inside their particle effect, and the pieces a
        // crate breaks into are named piece, piece1, piece_01 beside it.
        if (folder.StartsWith("heroes", StringComparison.OrdinalIgnoreCase) || folder is "particle" or "dev" or "editor" or "tools" ||
            BreakPiece().IsMatch(leaf) || leaf is "null" or "error")
        {
            return null;
        }

        return folder is "architecture" or "railings" or "pipes" or "backdrop" ? PropKind.Buildings : PropKind.Scenery;
    }

    public static string Title(PropKind kind) => kind switch
    {
        PropKind.TroopersAndBosses => "Troopers and bosses",
        PropKind.Breakables => "Boxes and breakables",
        PropKind.Buildings => "Building pieces",
        _ => kind.ToString(),
    };

    /// <summary>Whether a search word appears in what the list shows of a prop or in its path.</summary>
    public static bool Matches(PropSummary prop, string word) =>
        prop.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
        || prop.Id.Contains(word.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase)
        || Title(prop.Kind).Contains(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>A file name made readable: <c>models/items/item_crate/item_crate.vmdl</c> becomes <c>Item Crate</c>.</summary>
    public static string TidyName(string modelPath) => Tidy(IdOf(modelPath).Split('/')[^1]);

    /// <summary><c>Barrel Mimic III</c> is the third rank of one creature, and the ranks share a model.</summary>
    public static string WithoutRank(string officialName) => Rank().Replace(officialName.Trim(), "");

    /// <summary>
    /// Gives every record a name no other one has, because the name is also the export folder's. Records that share an
    /// official name are told apart by what differs in their file names: <c>Crabbage Pot (small)</c> and <c>(large)</c>.
    /// Tidied file names that clash are told apart by their folder.
    /// </summary>
    public static IReadOnlyList<PropSummary> Name(IEnumerable<PropRecord> records)
    {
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
        foreach (var group in distinct.Values.GroupBy(static r => r.OfficialName is { } n ? WithoutRank(n) : TidyName(r.ModelPath), StringComparer.OrdinalIgnoreCase))
        {
            var members = group.ToList();
            var differences = members.Count == 1 ? [""] : Differences([.. members.Select(static m => IdOf(m.ModelPath).Split('/')[^1])]);
            for (var i = 0; i < members.Count; i++)
            {
                named.Add((members[i], differences[i].Length > 0 ? $"{group.Key} ({differences[i]})" : group.Key));
            }
        }

        // What still clashes (the same file name in two folders) gets its folder, and past that its whole path.
        named = Separate(named, static r => string.Join(' ', IdOf(r.ModelPath).Split('/')[..^1].TakeLast(1).Select(static f => f.Replace('_', ' '))));
        named = Separate(named, static r => IdOf(r.ModelPath).Replace('/', ' '));

        return [.. named
            .Select(static n => new PropSummary(IdOf(n.Record.ModelPath), n.Name, n.Record.OfficialName is not null, n.Record.ModelPath, n.Record.Kind))
            .OrderBy(static p => p.Kind)
            .ThenBy(static p => p.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static List<(PropRecord Record, string Name)> Separate(List<(PropRecord Record, string Name)> named, Func<PropRecord, string> detail)
    {
        var clashing = named.GroupBy(static n => n.Name, StringComparer.OrdinalIgnoreCase).Where(static g => g.Count() > 1).Select(static g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return clashing.Count == 0 ? named : [.. named.Select(n => clashing.Contains(n.Name) ? (n.Record, $"{TidyName(n.Record.ModelPath)} ({detail(n.Record)})") : n)];
    }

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
