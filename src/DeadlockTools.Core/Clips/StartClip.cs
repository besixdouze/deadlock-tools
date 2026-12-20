namespace DeadlockTools.Core.Clips;

public static class StartClip
{
    /// <summary>
    /// The clip to open on: never the bind pose. The override when it names one of the clips (by glTF name, path or
    /// leaf name). Else an Idle clip that is a full pose and actually plays (more than one frame), preferring the
    /// name tokens "weapon" and "stand" (the stance a hero is in most of the game), then the simplest name.
    /// Else the first full-pose clip.
    /// </summary>
    public static ClipInfo? Choose(IReadOnlyList<ClipInfo> clips, string? overrideClip)
    {
        var usable = clips.Where(static c => c.Loaded).ToList();
        if (overrideClip is { Length: > 0 })
        {
            var forced = usable.FirstOrDefault(c => c.GltfName.Equals(overrideClip, StringComparison.OrdinalIgnoreCase)
                || c.Path.Equals(overrideClip, StringComparison.OrdinalIgnoreCase)
                || c.Name.Equals(overrideClip, StringComparison.OrdinalIgnoreCase));
            if (forced is not null)
            {
                return forced;
            }
        }

        return usable.Where(static c => c.Group == "Idle" && !c.Additive)
                .OrderByDescending(static c => c.Frames > 1)
                .ThenByDescending(static c => Score(c.Name))
                .ThenBy(static c => c.Name.Split('_').Length)
                .ThenBy(static c => c.GltfName, StringComparer.Ordinal)
                .FirstOrDefault()
            ?? usable.FirstOrDefault(static c => !c.Additive && c.Frames > 1)
            ?? usable.FirstOrDefault(static c => !c.Additive)
            ?? usable.FirstOrDefault();
    }

    private static int Score(string leafName)
    {
        var tokens = leafName.ToLowerInvariant().Split('_');
        return (tokens.Contains("weapon") ? 2 : 0) + (tokens.Contains("stand") ? 1 : 0);
    }
}
