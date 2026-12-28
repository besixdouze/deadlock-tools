using System.Numerics;
using DeadlockTools.Source2.Vpk;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.ResourceTypes.ModelAnimation;

namespace DeadlockTools.Source2.Skeletons;

/// <summary>Where the bones are, in the model's space, by bone index.</summary>
internal static class PoseReader
{
    /// <summary>The bind pose, which is an A pose for nearly every hero.</summary>
    public static Vector3[] BindPose(Model model)
    {
        var bones = model.Skeleton.Bones;
        var positions = new Vector3[bones.Length];
        foreach (var bone in bones)
        {
            var world = bone.BindPose;
            for (var parent = bone.Parent; parent is not null; parent = parent.Parent)
            {
                world *= parent.BindPose;
            }

            positions[bone.Index] = world.Translation;
        }

        return positions;
    }

    /// <summary>
    /// The first frame of an animation graph clip, put on the model's skeleton by bone name as the exporter does.
    /// Null when the clip or its skeleton cannot be read, or moves none of the model's bones.
    /// </summary>
    public static Vector3[]? FirstFrame(GameSession session, Model model, string clipPath)
    {
        if (!AnimationGraphLoader.LoadClips([clipPath], session.Loader).TryGetValue(clipPath, out var clip)
            || Skeleton.FromSkeletonResource(session.Loader, clip.TargetSkeletonName) is not { } source)
        {
            return null;
        }

        var retargeter = new SkeletonRetargeter(model.Skeleton, source);
        if (!retargeter.HasMappedBones)
        {
            return null;
        }

        var frame = new Frame(source, model.FlexControllers) { FrameIndex = 0 };
        clip.DecodeFrame(frame);
        if (clip.IsAdditive)
        {
            clip.ComposeAdditiveOverBindPose(frame.Bones, source);
        }

        var world = new Matrix4x4[model.Skeleton.Bones.Length];
        retargeter.Retarget(frame, world);
        return [.. world.Select(static m => m.Translation)];
    }
}
