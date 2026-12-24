using DeadlockTools.Core.Clips;
using DeadlockTools.Source2.Vpk;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;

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
        var repeating = FindRepeating(model, session);
        var clips = new List<ClipInfo>(names.Count);

        foreach (var name in names)
        {
            if (loaded.TryGetValue(name, out var clip))
            {
                clips.Add(new ClipInfo(name, clip.FrameCount, clip.Fps, clip.Duration, clip.IsAdditive, clip.TargetSkeletonName, Loaded: true, repeating.Contains(name)));
            }
            else
            {
                var shipped = session.ExistsCompiled(name);
                clips.Add(new ClipInfo(name, 0, 0, 0, false, "", Loaded: false, Shipped: shipped));
                warnings.Add(shipped
                    ? $"The animation graph uses {name}, but it could not be read."
                    : $"The animation graph names {name}, but Valve has not put that file in the game.");
            }
        }

        return clips;
    }

    /// <summary>
    /// The animations stored in the model itself, for props the game moves without an animation graph (the rat king's rats,
    /// the bounce pad). Each is identified by its name, because there is no clip file.
    /// </summary>
    public static List<ClipInfo> ReadSequences(Model model, GameSession session) =>
        [.. model.GetAllAnimations(session.Loader, includeAnimationGraphClips: false)
            .Where(static a => a.FrameCount > 0)
            .DistinctBy(static a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static a => new ClipInfo(a.Name, a.FrameCount, a.Fps, a.Duration, a.IsAdditive, a.TargetSkeletonName, Loaded: true))];

    /// <summary>
    /// The clips the game lets repeat. The graph says so where it plays a clip (<c>m_bAllowLooping</c> on the clip node),
    /// or on the blend that mixes it with its neighbours: running in eight directions is one repeating blend of clips
    /// that are not marked themselves.
    /// </summary>
    private static HashSet<string> FindRepeating(Model model, GameSession session)
    {
        var repeating = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var waiting = new Stack<string>(model.AnimGraph2References.Select(static reference => reference.Item2));
        while (waiting.TryPop(out var path))
        {
            if (!visited.Add(path) || session.Loader.LoadFileCompiled(path)?.DataBlock is not BinaryKV3 graph)
            {
                continue;
            }

            var root = graph.Data.Root;
            var resources = root.GetArray<string>("m_resources") ?? [];
            var nodes = root.GetArray("m_nodes") ?? [];
            var inRepeatingBlend = nodes
                .Where(static node => node.ContainsKey("m_sourceNodeIndices") && node.GetBooleanProperty("m_bAllowLooping"))
                .SelectMany(static node => node.GetIntegerArray("m_sourceNodeIndices"))
                .ToHashSet();

            for (var i = 0; i < nodes.Count; i++)
            {
                var slot = nodes[i].GetInt32Property("m_nDataSlotIdx", -1);
                if (slot >= 0 && slot < resources.Length && (nodes[i].GetBooleanProperty("m_bAllowLooping") || inRepeatingBlend.Contains(i)))
                {
                    repeating.Add(resources[slot]);
                }
            }

            foreach (var nested in resources.Where(static r => r.EndsWith(".vnmgraph", StringComparison.OrdinalIgnoreCase)))
            {
                waiting.Push(nested);
            }
        }

        return repeating;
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
