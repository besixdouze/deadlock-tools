using System.Text.RegularExpressions;

namespace DeadlockTools.Core.Audio;

/// <summary>A sound file's path taken apart.</summary>
/// <param name="Speaker">The folder it belongs to, e.g. <c>haze</c>, or for effects the hero's folder there, e.g. <c>geist</c>.</param>
/// <param name="Folder">The folder below that: <c>ping</c>, <c>emote</c>, <c>a4_lasso</c>, or empty.</param>
/// <param name="Name">The file name without extension.</param>
/// <param name="Effect">Which kind of effect (<c>Ability</c>, <c>Weapon</c>, ...), or null for a voice line.</param>
public sealed record SoundPlace(string Speaker, string Folder, string Name, string? Effect);

/// <summary>
/// How the game's sounds are sorted and named. Valve's file names say who speaks, about whom and when; the rules read
/// them, so no line and no hero is listed here and what a patch adds shows up by itself.
/// </summary>
public static partial class SoundRules
{
    private const string VoiceRoot = "sounds/vo/";

    /// <summary>Lines of at most this many speakers with the same name belong to an ability only they have.</summary>
    private const int FewSpeakers = 2;

    /// <summary>Folders with one folder per hero, and what is in them.</summary>
    private static readonly (string Root, string Effect)[] EffectRoots =
    [
        ("sounds/abilities/", "Ability"),
        ("sounds/weapons/", "Weapon"),
        ("sounds/player/movement/", "Movement"),
        ("sounds/player/footsteps/", "Footsteps"),
    ];

    private static readonly Dictionary<string, SoundGroup> GroupByWord = new(StringComparer.Ordinal)
    {
        ["kill"] = SoundGroup.Kills,
        ["killstreak"] = SoundGroup.Kills,
        ["streak"] = SoundGroup.Kills,
        ["revenge"] = SoundGroup.Kills,
        ["melee"] = SoundGroup.Kills,
        ["assisted"] = SoundGroup.Kills,
        ["ally"] = SoundGroup.OtherHeroes,
        ["allies"] = SoundGroup.OtherHeroes,
        ["enemy"] = SoundGroup.OtherHeroes,
        ["portrait"] = SoundGroup.OtherHeroes,
        ["power"] = SoundGroup.Abilities,
        ["ult"] = SoundGroup.Abilities,
        ["bespoke"] = SoundGroup.Abilities,
        ["shop"] = SoundGroup.Items,
        ["pick"] = SoundGroup.Items,
        ["money"] = SoundGroup.Items,
        ["ap"] = SoundGroup.Items,
        ["use"] = SoundGroup.Items,
        ["anim"] = SoundGroup.Efforts,
        ["respawn"] = SoundGroup.Match,
        ["select"] = SoundGroup.Menus,
        ["unselect"] = SoundGroup.Menus,
        ["happy"] = SoundGroup.Menus,
        ["sad"] = SoundGroup.Menus,
        ["angry"] = SoundGroup.Menus,
        ["concerned"] = SoundGroup.Menus,
    };

    public static string Title(SoundGroup group) => group switch
    {
        SoundGroup.OtherHeroes => "Allies and enemies",
        SoundGroup.Items => "Items and shop",
        SoundGroup.Menus => "Hero select and moods",
        SoundGroup.Efforts => "Efforts and pain",
        SoundGroup.Effects => "Sound effects",
        _ => group.ToString(),
    };

    /// <summary>Takes a path apart, or null for a sound that belongs to nobody: ambience, music, physics.</summary>
    public static SoundPlace? Place(string path)
    {
        var dot = path.LastIndexOf('.');
        var id = (dot > path.LastIndexOf('/') ? path[..dot] : path).ToLowerInvariant();
        if (id.StartsWith(VoiceRoot, StringComparison.Ordinal))
        {
            var parts = id[VoiceRoot.Length..].Split('/');
            // The announcers share a folder: each of its folders is somebody. Every line of a hero starts with the hero's ID.
            var depth = parts.Length > 2 && !parts[^1].StartsWith(parts[0] + "_", StringComparison.Ordinal) && !IsPartFolder(parts[1]) ? 2 : 1;
            return parts.Length <= depth ? null : new SoundPlace(string.Join('/', parts[..depth]), string.Join('/', parts[depth..^1]), parts[^1], null);
        }

        foreach (var (root, effect) in EffectRoots)
        {
            if (id.StartsWith(root, StringComparison.Ordinal))
            {
                var parts = id[root.Length..].Split('/');
                return parts.Length < 2 ? null : new SoundPlace(parts[0], string.Join('/', parts[1..^1]), parts[^1], effect);
            }
        }

        return null;
    }

    private static bool IsPartFolder(string folder) => folder is "ping" or "emote";

    /// <summary>What is left of a voice line's name without its speaker: <c>kill_shiv_01</c>.</summary>
    public static string Rest(SoundPlace place)
    {
        var speaker = place.Speaker[(place.Speaker.LastIndexOf('/') + 1)..];
        return place.Name.StartsWith(speaker + "_", StringComparison.Ordinal) ? place.Name[(speaker.Length + 1)..] : place.Name;
    }

    /// <summary>The name without the numbers of its recordings, which is the same for every speaker: <c>use_echo_shard</c>.</summary>
    public static string Stem(string rest) => TakeNumbers().Replace(rest, "");

    /// <param name="speakersWithStem">How many speakers have a line with the same <see cref="Stem"/>.</param>
    public static SoundGroup GroupOf(SoundPlace place, int speakersWithStem)
    {
        if (place.Effect is not null)
        {
            return SoundGroup.Effects;
        }

        if (IsPartFolder(place.Folder))
        {
            return place.Folder == "ping" ? SoundGroup.Pings : SoundGroup.Efforts;
        }

        var rest = Rest(place);
        if (ConversationOf(rest) is not null)
        {
            return SoundGroup.Conversations;
        }

        var words = rest.Split('_').Select(static w => w.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')).ToArray();
        var known = words.Where(GroupByWord.ContainsKey).Select(static w => (SoundGroup?)GroupByWord[w]).FirstOrDefault();
        return known switch
        {
            // use_power1 is an ability, use_echo_shard an item, and use_hook, which one hero has, that hero's ability again.
            SoundGroup.Items when words.Contains("power") || words.Contains("use") && speakersWithStem <= FewSpeakers => SoundGroup.Abilities,
            { } group => group,
            null when speakersWithStem <= FewSpeakers => SoundGroup.Abilities,
            null => SoundGroup.Match,
        };
    }

    /// <summary>The conversation a line belongs to, or null.</summary>
    public static ConversationPlace? ConversationOf(string rest)
    {
        var match = ConversationName().Match(rest);
        if (!match.Success)
        {
            return null;
        }

        var take = match.Groups["take"];
        return new ConversationPlace(
            match.Groups["key"].Value,
            int.Parse(match.Groups["order"].Value, System.Globalization.CultureInfo.InvariantCulture),
            take.Success ? Math.Max(1, int.Parse(take.Value, System.Globalization.CultureInfo.InvariantCulture)) : 0);
    }

    /// <summary>A readable name for a sound: <c>Kill Shiv</c>, <c>Use power 1</c>, <c>Weapon: reload clip in 1</c>.</summary>
    /// <param name="heroes">The names players see, by the word the files use.</param>
    /// <param name="ownerWords">For effects: the words that only repeat whose sound it is.</param>
    public static string TitleOf(SoundPlace place, IReadOnlyDictionary<string, string> heroes, IReadOnlySet<string>? ownerWords = null)
    {
        if (place.Effect is { } effect)
        {
            // Folders are part of the name here: weapons/dynamo/reload/clip_in_1, and the file often repeats them.
            var parts = $"{place.Folder}/{place.Name}".Split('/', StringSplitOptions.RemoveEmptyEntries);
            var folders = parts[..^1].Where(f => !parts[^1].StartsWith(f + "_", StringComparison.Ordinal));
            // "Weapon: weapon fire" says it twice, and wpn is short for it. lp is a sound that goes round until the game stops it.
            var words = folders.Append(parts[^1]).SelectMany(static p => p.Split('_', '-'))
                .Where(w => w.Length > 0 && ownerWords?.Contains(w) != true && w != "wpn" && !effect.TrimEnd('s').Equals(w.TrimEnd('s'), StringComparison.OrdinalIgnoreCase))
                .Select(static w => w is "lp" ? "loop" : w).ToList();
            var said = words.Where((w, place) => place == 0 || w != words[place - 1]).ToList();
            return said.Count == 0 ? effect : $"{effect}: {string.Join(' ', said)}";
        }

        var named = string.Join(' ', Stem(Rest(place)).Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w =>
            heroes.TryGetValue(w, out var hero) ? hero
            : w == "anyhero" ? "any hero"
            : NumberedWord().Replace(w, "$1 $2")));
        return named.Length == 0 ? "Line" : char.ToUpperInvariant(named[0]) + named[1..];
    }

    /// <summary>The name an export gives a sound. Voice lines keep the game's; effects are called fire/14 there, so they get their folders in front.</summary>
    public static string FileNameOf(SoundPlace place) => place.Effect is { } effect
        ? $"{effect.ToLowerInvariant()}_{(place.Folder.Length > 0 ? place.Folder.Replace('/', '_') + "_" : "")}{place.Name}"
        : place.Name;

    /// <summary>
    /// Joins what is said to the files. The game names a subtitle after its file and where it is heard
    /// (<c>haze_kill_shiv_01_hero_3d</c>); the longest file name that fits is the right one.
    /// </summary>
    /// <param name="names">The file names, without folder and extension.</param>
    public static Dictionary<string, string> MatchText(IEnumerable<string> names, IEnumerable<KeyValuePair<string, string>> tokens)
    {
        var files = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (token, text) in tokens)
        {
            for (var end = token.Length; end > 0; end = token.LastIndexOf('_', end - 1))
            {
                if (files.TryGetValue(token[..end], out var file))
                {
                    // What follows says where it is heard. A number means the text of another recording, which did not ship.
                    if (!AnotherRecording().IsMatch(token.AsSpan(end)))
                    {
                        result.TryAdd(file, Tidy(text));
                    }

                    break;
                }
            }
        }

        return result;
    }

    /// <summary>The conversations a speaker takes part in, each with everybody's lines.</summary>
    /// <param name="lines">Lines of any speakers, those of conversations among them.</param>
    /// <param name="nameOf">The name of a speaker by ID.</param>
    public static IReadOnlyList<SoundConversation> Conversations(string speaker, IEnumerable<SoundLine> lines, Func<string, string> nameOf)
    {
        var found = lines.Where(static l => l.Conversation is not null)
            .GroupBy(static l => l.Conversation!.Key, StringComparer.Ordinal)
            .Where(g => g.Any(l => l.Speaker == speaker))
            .Select(g => (g.Key, Others: string.Join(" and ", g.Select(static l => l.Speaker).Distinct(StringComparer.Ordinal).Where(s => s != speaker).Select(nameOf).Order(StringComparer.CurrentCultureIgnoreCase)),
                Lines: g.OrderBy(static l => l.Conversation!.Order).ThenBy(static l => l.Conversation!.Take).ThenBy(static l => l.Path, StringComparer.Ordinal).ToList()));
        return [.. found.GroupBy(static c => c.Others, StringComparer.Ordinal)
            .OrderBy(static g => g.Key.Length == 0).ThenBy(static g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .SelectMany(static g => g.OrderBy(static c => c.Key, StringComparer.Ordinal)
                .Select((c, place) => new SoundConversation(c.Key, $"{(g.Key.Length == 0 ? "Alone" : $"With {g.Key}")}, {place + 1}", c.Lines)))];
    }

    /// <summary>A group by its title or a word of it, as typed: <c>kills</c>, <c>items</c>, <c>effects</c>. Null when none fits.</summary>
    public static SoundGroup? ParseGroup(string text) => Enum.GetValues<SoundGroup>()
        .Where(g => Title(g).Equals(text, StringComparison.OrdinalIgnoreCase) || g.ToString().Equals(text, StringComparison.OrdinalIgnoreCase)
            || Title(g).Split(' ').Contains(text, StringComparer.OrdinalIgnoreCase))
        .Select(static g => (SoundGroup?)g).FirstOrDefault();

    /// <summary>Whether a search word appears in what is said, in the title or in the file name.</summary>
    public static bool Matches(SoundLine line, string word) =>
        line.Text?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true
        || line.Title.Contains(word, StringComparison.CurrentCultureIgnoreCase)
        || line.FileName.Contains(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>Sentences in the game's text are apart by one space or two.</summary>
    private static string Tidy(string text) => Spaces().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // kill_shiv_01, kill_shiv_01_alt_02, use_power4_01-imported, select_02_a. The 1 of use_power1_01 stays.
    [GeneratedRegex(@"(?:_\d+|_alt|-imported|(?<=\d)_[a-z](?=$|_))+$")]
    private static partial Regex TakeNumbers();

    [GeneratedRegex(@"^_(?:alt|\d+)(?:_|$)", RegexOptions.IgnoreCase)]
    private static partial Regex AnotherRecording();

    [GeneratedRegex(@"^(?<key>.+_convo\d+)_(?<order>\d+)(?:(?:_alt)?_(?<take>\d+))?")]
    private static partial Regex ConversationName();

    [GeneratedRegex(@"^([a-z]{3,})(\d+)$")]
    private static partial Regex NumberedWord();
}
