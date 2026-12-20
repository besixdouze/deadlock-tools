using DeadlockTools.Core.Weapons;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockTools.Source2.Skeletons;

/// <summary>Skeleton extraction: bone names and hierarchy in model bone order.</summary>
internal static class SkeletonReader
{
    public static List<BoneRef> Bones(Model model) =>
        [.. model.Skeleton.Bones.Select(static b => new BoneRef(b.Name, b.Parent?.Index ?? -1))];

    /// <summary>Parentless bones. Deadlock skeletons usually have two, pelvis and root_motion.</summary>
    public static List<string> Roots(Model model) => [.. model.Skeleton.Roots.Select(static b => b.Name)];
}
