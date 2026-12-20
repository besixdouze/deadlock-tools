namespace DeadlockTools.Core.Clips;

/// <summary>A named clip selection on the hero screen.</summary>
public enum ClipPreset
{
    /// <summary>The start clip plus one walk, run, sprint, jump, air loop and landing clip, where the hero has them.</summary>
    Essentials,

    /// <summary>Every clip of the Idle, Movement and Jump groups.</summary>
    AllMovement,

    /// <summary>Every clip.</summary>
    Everything,
}

/// <summary>
/// Picks clips for a preset by whole name tokens, like <see cref="ClipGrouper"/>, so a new hero needs no list.
/// </summary>
public static class ClipPresets
{
    public static string Label(ClipPreset preset) => preset switch
    {
        ClipPreset.Essentials => "Essentials",
        ClipPreset.AllMovement => "All movement",
        ClipPreset.Everything => "Everything",
        _ => preset.ToString(),
    };

    /// <summary>The motions Essentials looks for, in the order it lists them, each as the tokens a clip needs one of.</summary>
    private static readonly (string Motion, string[] AnyOf, string[]? AllOf)[] EssentialMotions =
    [
        ("walk", ["walk"], null),
        ("run", ["run"], null),
        ("sprint", ["sprint"], null),
        ("jump", ["jump"], null),
        ("air loop", ["air", "fall", "falling"], ["loop"]),
        ("landing", ["land", "landing"], null),
    ];

    private const string DefaultStance = "weapon";

    private static readonly HashSet<string> ForwardTokens = new(["n", "forward", "fwd", "f"], StringComparer.Ordinal);

    // Variants Essentials passes over while a plain clip of the same motion exists.
    private static readonly HashSet<string> VariantTokens = new(["crouch", "crouched", "zipline", "dash", "air", "wall"], StringComparer.Ordinal);

    private static readonly HashSet<string> MovementGroups = new(["Idle", "Movement", "Jump"], StringComparer.Ordinal);

    public static IReadOnlyList<ClipInfo> Select(ClipPreset preset, IReadOnlyList<ClipInfo> clips, string? startClipOverride) => preset switch
    {
        ClipPreset.Everything => clips,
        ClipPreset.AllMovement => [.. clips.Where(static c => MovementGroups.Contains(c.Group))],
        ClipPreset.Essentials => Essentials(clips, startClipOverride),
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };

    /// <summary>
    /// The start clip, then for each motion the best full-pose clip that plays: one that shares the start clip's
    /// stance token (its first token, e.g. <c>weapon</c>), else the weapon stance heroes are in most of the game (as
    /// <see cref="StartClip"/>); is not a variant (crouch, zipline, dash); faces forward; and has the fewest tokens.
    /// A motion the hero has no such clip for is left out.
    /// </summary>
    public static IReadOnlyList<ClipInfo> Essentials(IReadOnlyList<ClipInfo> clips, string? startClipOverride)
    {
        var chosen = new List<ClipInfo>();
        var start = StartClip.Choose(clips, startClipOverride);
        if (start is not null)
        {
            chosen.Add(start);
        }

        var stance = start is null ? null : ClipGrouper.Tokenize(start.Name).FirstOrDefault();
        var usable = clips.Where(static c => c.Loaded && !c.Additive && c.Frames > 1).ToList();

        foreach (var (motion, anyOf, allOf) in EssentialMotions)
        {
            var best = usable
                .Select(c => (Clip: c, Tokens: ClipGrouper.Tokenize(c.Name).ToList()))
                .Where(x => x.Tokens.Any(anyOf.Contains) && (allOf is null || allOf.All(x.Tokens.Contains)))
                .Where(x => !chosen.Contains(x.Clip))
                .OrderBy(x => x.Tokens.Count(t => VariantTokens.Contains(t) && !anyOf.Contains(t)))
                .ThenByDescending(x => stance is not null && x.Tokens.Contains(stance))
                .ThenByDescending(static x => x.Tokens.Contains(DefaultStance))
                .ThenByDescending(x => x.Tokens.Any(ForwardTokens.Contains))
                .ThenBy(x => x.Tokens.Count)
                .ThenBy(x => x.Clip.Name, StringComparer.Ordinal)
                .Select(static x => x.Clip)
                .FirstOrDefault();

            if (best is not null)
            {
                chosen.Add(best);
            }
        }

        return chosen;
    }
}
