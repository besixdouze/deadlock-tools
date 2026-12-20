namespace DeadlockTools.Core.Skeletons;

public static class SkeletonNames
{
    /// <summary>
    /// Cloth simulation particles that the model stores as parentless bones named <c>$cloth_m{mesh}p{particle}</c>.
    /// The game moves them with physics, not with clips.
    /// </summary>
    public static bool IsClothBone(string name) => name.StartsWith("$cloth_", StringComparison.Ordinal);
}
