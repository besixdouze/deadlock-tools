using DeadlockTools.Core.Clips;
using DeadlockTools.Source2.Vpk;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockTools.Source2.Animations;

/// <summary>
/// Animation discovery. Clips come from the model's animation graphs, never from scanning folders: some heroes
/// keep their clips elsewhere. The folders are only used to report clips no graph references.
/// </summary>
internal static class ClipReader
{
    public static List<ClipInfo> ReadGraphClips(Model model, GameSession session, List<string> warnings)
    {
        var names = AnimationGraphLoader.GetClipNames(model, session.Loader);

        // Reads clip headers and keeps the compressed pose data; frames are decoded only on preview or export.
        var loaded = AnimationGraphLoader.LoadClips(names, session.Loader);
        var clips = new List<ClipInfo>(names.Count);

        foreach (var name in names)
        {
            if (loaded.TryGetValue(name, out var clip))
            {
                clips.Add(new ClipInfo(name, clip.FrameCount, clip.Fps, clip.Duration, clip.IsAdditive, clip.TargetSkeletonName, Loaded: true));
            }
            else
            {
                clips.Add(new ClipInfo(name, 0, 0, 0, false, "", Loaded: false));
                warnings.Add($"The animation graph references {name}, but it could not be loaded.");
            }
        }

        return clips;
    }

    /// <summary>Clip files in the folders the graph clips come from that no graph references.</summary>
    public static List<string> FindUnreferenced(IReadOnlyList<ClipInfo> clips, GameSession session)
    {
        var referenced = clips.Select(static c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = clips.Select(static c => c.Path[..Math.Max(0, c.Path.LastIndexOf('/'))]).Distinct(StringComparer.OrdinalIgnoreCase);

        return [.. folders
            .SelectMany(folder => session.ListFolder(folder, "vnmclip"))
            .Where(path => !referenced.Contains(path))
            .Order(StringComparer.Ordinal)];
    }
}
