namespace DeadlockTools.Core.Clips;

/// <summary>
/// Groups clips for display by whole name tokens split on '_', never by substring ("hair" is not "air").
/// The first rule with a matching token wins. Every clip gets exactly one group, so grouping never hides a clip.
/// </summary>
public static class ClipGrouper
{
    public const string Other = "Other";

    private static readonly (string Group, HashSet<string> Tokens)[] Rules =
    [
        ("Hit and death", Set("hit", "flinch", "death", "die", "dead", "stun", "stunned", "stagger", "knockdown", "knockback", "pain")),
        ("Attack", Set("shoot", "fire", "attack", "melee", "reload", "punch", "parry", "swing", "slash", "stab", "throw")),
        ("Aim", Set("aim", "aimmatrix")),
        ("Jump", Set("jump", "land", "landing", "fall", "falling", "air", "airborne", "doublejump", "apex")),
        ("Movement", Set("run", "walk", "sprint", "strafe", "dash", "slide", "mantle", "move", "turn", "zipline", "climb", "rope", "step", "jog")),
        ("Abilities", Set("ability", "cast", "ult", "ultimate", "channel")),
        ("Interface", Set("ui", "reveal", "portrait", "menu", "emote", "taunt", "dance", "wave", "victory", "defeat")),
        ("Idle", Set("idle", "stand", "pose")),
    ];

    public static IReadOnlyList<string> GroupsInDisplayOrder { get; } = [.. Rules.Select(static r => r.Group), Other];

    public static string GroupOf(string clipName)
    {
        foreach (var (group, tokens) in Rules)
        {
            foreach (var token in Tokenize(clipName))
            {
                if (tokens.Contains(token))
                {
                    return group;
                }
            }
        }

        return Other;
    }

    /// <summary>
    /// Lower-case tokens of a clip leaf name. A twin such as <c>aim_idle.vnmclip+non_additive</c>
    /// is tokenized by its base name.
    /// </summary>
    public static IEnumerable<string> Tokenize(string clipName)
    {
        var baseName = clipName;
        var dot = baseName.IndexOf('.', StringComparison.Ordinal);
        if (dot >= 0)
        {
            baseName = baseName[..dot];
        }

        return baseName.ToLowerInvariant().Split('_', StringSplitOptions.RemoveEmptyEntries);
    }

    private static HashSet<string> Set(params string[] tokens) => new(tokens, StringComparer.Ordinal);
}
