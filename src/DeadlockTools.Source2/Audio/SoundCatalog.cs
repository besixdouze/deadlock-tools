using DeadlockTools.Core.Audio;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Props;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Vpk;

namespace DeadlockTools.Source2.Audio;

/// <summary>
/// Who has sounds, and which. The voice lines are in <c>sounds/vo/&lt;hero&gt;</c>; what they say is in the game's
/// subtitles. The sounds of abilities, weapons and steps lie in folders named after the hero.
/// </summary>
public sealed class SoundCatalog(GameSession session, OverridesFile? overrides = null)
{
    public const string TextFile = "resource/localization/citadel_generated_vo/citadel_generated_vo_english.txt";

    private Content? content;

    /// <summary>Heroes by name, then the others. Reads names and subtitles, no sound; about a second the first time.</summary>
    public IReadOnlyList<Speaker> Speakers() => Read().Speakers;

    /// <summary>Whether the subtitles were found; without them lines show a name made from their file's.</summary>
    public bool HasText => Read().HasText;

    /// <summary>Everything one speaker has, by group and then by name.</summary>
    public IReadOnlyList<SoundLine> Lines(Speaker speaker) => Read().Lines[speaker.Id];

    /// <summary>The conversations a speaker takes part in, with what the others say.</summary>
    public IReadOnlyList<SoundConversation> Conversations(Speaker speaker)
    {
        var read = Read();
        var names = read.Speakers.ToDictionary(static s => s.Id, static s => s.Name, StringComparer.Ordinal);
        var keys = read.Lines[speaker.Id].Select(static l => l.Conversation?.Key).OfType<string>().Distinct(StringComparer.Ordinal);
        return SoundRules.Conversations(speaker.Id, keys.SelectMany(k => read.Conversations[k]), id => names[id]);
    }

    /// <summary>A speaker's own sounds, and what others say in their conversations.</summary>
    public IReadOnlyList<SoundLine> LinesWithReplies(Speaker speaker) =>
        [.. Lines(speaker), .. Conversations(speaker).SelectMany(static c => c.Lines).Where(l => l.Speaker != speaker.Id)];

    /// <summary>Finds a speaker by ID, by a hero's ID, or by name.</summary>
    public Speaker Find(string idOrName)
    {
        var all = Speakers();
        return all.FirstOrDefault(s => s.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(s => s.Hero?.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase) == true)
            ?? all.FirstOrDefault(s => s.Name.Equals(idOrName, StringComparison.CurrentCultureIgnoreCase))
            ?? throw new AssetFailureException(FailureKind.BrokenRelationship, idOrName, $"Nobody called \"{idOrName}\" has sounds. Run the audio command to list who does.");
    }

    private Content Read() => content ??= Build();

    private Content Build()
    {
        var heroes = new HeroCatalog(session, overrides).List();
        var owners = new HeroOwners(heroes);
        var byWord = heroes.Where(static h => h.NameIsLocalized).ToDictionary(static h => Word(h), StringComparer.Ordinal);

        var files = new List<(string Path, SoundPlace Place, string Speaker)>();
        foreach (var path in session.ListAll("vsnd"))
        {
            if (SoundRules.Place(path) is not { } place)
            {
                continue;
            }

            // Effects are filed under any name a hero has (geist, archer, mokrill); voices always under the ID.
            var speaker = place.Effect is null ? place.Speaker : owners.OfFolder(place.Speaker) is { } owner ? Word(owner) : null;
            if (speaker is not null)
            {
                files.Add((path, place, speaker));
            }
        }

        var text = SoundRules.MatchText(files.Where(static f => f.Place.Effect is null).Select(static f => f.Place.Name), Localization.Read(session, TextFile));
        var speakersWithStem = files.Where(f => f.Place.Effect is null && byWord.ContainsKey(f.Speaker))
            .Select(static f => (Stem: SoundRules.Stem(SoundRules.Rest(f.Place)), f.Speaker)).Distinct()
            .CountBy(static f => f.Stem).ToDictionary(StringComparer.Ordinal);
        // Only heroes with a voice are talked about; an ID such as "base" is a word like any other.
        var spoken = files.Where(static f => f.Place.Effect is null).Select(static f => f.Speaker).ToHashSet(StringComparer.Ordinal);
        var names = byWord.Where(h => spoken.Contains(h.Key)).ToDictionary(static h => h.Key, static h => h.Value.Name, StringComparer.Ordinal);

        var speakers = new List<Speaker>();
        var lines = new Dictionary<string, IReadOnlyList<SoundLine>>(StringComparer.Ordinal);
        Dictionary<string, string>? mainText = null;
        foreach (var group in files.GroupBy(static f => f.Speaker, StringComparer.Ordinal))
        {
            var hero = byWord.GetValueOrDefault(group.Key);
            var used = new HashSet<(SoundGroup, string)>();
            var own = new List<SoundLine>();
            foreach (var (path, place, speaker) in group.OrderBy(static f => f.Path, StringComparer.Ordinal))
            {
                var rest = SoundRules.Rest(place);
                var kind = hero is null ? SoundGroup.Lines : SoundRules.GroupOf(place, speakersWithStem.GetValueOrDefault(SoundRules.Stem(rest)));
                var name = SoundRules.FileNameOf(place);
                for (var copy = 2; !used.Add((kind, name)); copy++)
                {
                    name = $"{SoundRules.FileNameOf(place)}_{copy}";
                }

                own.Add(new SoundLine(path, speaker, kind,
                    SoundRules.TitleOf(place, names, place.Effect is null || hero is null ? null : OwnerWords(place, hero)),
                    place.Effect is null ? text.GetValueOrDefault(place.Name) : null,
                    name,
                    kind == SoundGroup.Conversations ? SoundRules.ConversationOf(rest) : null));
            }

            var display = hero?.Name ?? NameOf(group.Key, mainText ??= Localization.Read(session, Localization.MainFile));
            speakers.Add(new Speaker(group.Key, display, hero, own.Count));
            lines[group.Key] = [.. own.OrderBy(static l => l.Group).ThenBy(static l => l.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(static l => l.FileName, StringComparer.Ordinal)];
        }

        return new Content(
            [.. speakers.OrderBy(static s => s.Hero is null).ThenBy(static s => s.Name, StringComparer.CurrentCultureIgnoreCase)],
            lines,
            lines.Values.SelectMany(static l => l).Where(static l => l.Conversation is not null).ToLookup(static l => l.Conversation!.Key, StringComparer.Ordinal),
            text.Count > 0);
    }

    private static string Word(HeroSummary hero) => HeroRules.Word(hero.Id);

    private static HashSet<string> OwnerWords(SoundPlace place, HeroSummary hero) =>
        [place.Speaker, Word(hero), string.Concat(hero.Name.Where(char.IsLetter)).ToLowerInvariant()];

    /// <summary>The game names its other speakers npc_male_patron and so on; where it does not, the folder's name has to do.</summary>
    private static string NameOf(string speaker, Dictionary<string, string> text)
    {
        var folder = speaker[(speaker.LastIndexOf('/') + 1)..];
        return text.GetValueOrDefault($"npc_{folder}") ?? PropRules.TidyName(folder);
    }

    private sealed record Content(
        IReadOnlyList<Speaker> Speakers,
        IReadOnlyDictionary<string, IReadOnlyList<SoundLine>> Lines,
        ILookup<string, SoundLine> Conversations,
        bool HasText);
}
