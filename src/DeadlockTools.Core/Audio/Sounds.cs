using DeadlockTools.Core.Heroes;

namespace DeadlockTools.Core.Audio;

/// <summary>What a sound is for, in the order the Audio page lists them.</summary>
public enum SoundGroup
{
    /// <summary>What two characters say to each other before a match.</summary>
    Conversations,
    Kills,
    Abilities,

    /// <summary>Remarks about another hero: an ally or an enemy.</summary>
    OtherHeroes,
    Match,
    Items,

    /// <summary>Said when the hero is picked or dropped in the menu, and the moods.</summary>
    Menus,
    Pings,

    /// <summary>Grunts, pain and other sounds without words.</summary>
    Efforts,

    /// <summary>Not the voice: the hero's abilities, weapon and steps.</summary>
    Effects,

    /// <summary>Everything a speaker says who is no hero.</summary>
    Lines,
}

/// <summary>Someone, or something, with sounds of their own.</summary>
/// <param name="Id">The folder of the voice lines, e.g. <c>haze</c> or <c>announcer/female_patron</c>.</param>
/// <param name="Name">The name the game shows.</param>
/// <param name="Hero">The hero, or null for the others: patrons, shopkeepers, the newscaster.</param>
/// <param name="Count">How many sounds there are.</param>
public sealed record Speaker(string Id, string Name, HeroSummary? Hero, int Count);

/// <summary>Where a line stands in a conversation.</summary>
/// <param name="Key">The same for every line of one conversation, e.g. <c>match_start_atlas_haze_convo01</c>.</param>
/// <param name="Order">Its place, from 1.</param>
/// <param name="Take">0 for the line itself; 1 and more for other recordings of it.</param>
public sealed record ConversationPlace(string Key, int Order, int Take);

/// <summary>One sound file of the game.</summary>
/// <param name="Path">E.g. <c>sounds/vo/haze/haze_kill_shiv_01.vsnd</c>.</param>
/// <param name="Speaker">The <see cref="Speaker.Id"/> it belongs to.</param>
/// <param name="Title">What it is, made from the file name: <c>Kill Shiv</c>.</param>
/// <param name="Text">What is said, from the game's subtitles. Null when the game has none.</param>
/// <param name="FileName">The name an export gives it, without extension; no two sounds of a group share one.</param>
public sealed record SoundLine(string Path, string Speaker, SoundGroup Group, string Title, string? Text, string FileName, ConversationPlace? Conversation = null);

/// <summary>A conversation with all its lines, whoever says them, in order.</summary>
/// <param name="Title">Who else is in it, and which one it is: <c>With Haze, 2</c>.</param>
public sealed record SoundConversation(string Key, string Title, IReadOnlyList<SoundLine> Lines)
{
    /// <summary>The lines to play one after the other: one recording of each.</summary>
    public IReadOnlyList<SoundLine> Script => [.. Lines.GroupBy(static l => l.Conversation!.Order).Select(static g => g.MinBy(static l => l.Conversation!.Take)!)];
}
