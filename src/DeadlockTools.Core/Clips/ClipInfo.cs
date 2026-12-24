namespace DeadlockTools.Core.Clips;

/// <summary>An animation clip reached through the hero's animation graphs.</summary>
/// <param name="Path">Full resource path, e.g. <c>models/heroes_staging/haze/clips/weapon_stand_idle.vnmclip</c>. Clips are identified by this.</param>
/// <param name="Frames">Number of frame samples; the clip spans <c>Frames - 1</c> intervals.</param>
/// <param name="Duration">Seconds.</param>
/// <param name="Additive">AnimationBase.IsAdditive. Never guessed from the name.</param>
/// <param name="Skeleton">The skeleton the clip was authored on.</param>
/// <param name="Loaded">False when the graph references the clip but the file could not be read.</param>
/// <param name="Shipped">
/// False when the graph names a clip whose file Valve did not put in the game (<c>ui_hero_reveal</c> of 31 heroes in build
/// 6956). That is the game's own state, not a reading problem.
/// </param>
/// <param name="Loops">True when the game's animation graph lets the clip repeat somewhere it plays it.</param>
public sealed record ClipInfo(string Path, int Frames, float Fps, float Duration, bool Additive, string Skeleton, bool Loaded, bool Loops = false, bool Shipped = true)
{
    public const string Extension = ".vnmclip";

    /// <summary>Leaf name without extension, e.g. <c>weapon_stand_idle</c>. Leaf names can repeat across folders.</summary>
    public string Name => ClipNames.LeafName(Path);

    /// <summary>
    /// The path without its final extension: the animation name VRF writes and filters on. The package renames
    /// animations longer than Blender allows (<see cref="ClipNames.FitForBlender"/>); manifest gltf_name says which.
    /// </summary>
    public string GltfName => ClipNames.GltfName(Path);

    public string Group => ClipGrouper.GroupOf(Name);
}

public static class ClipNames
{
    /// <summary>
    /// Blender's glTF importer (io_scene_gltf2 <c>find_unused_name</c>) cuts animation names to 63 bytes and numbers
    /// clashes (.001, .002), so a cut name can no longer be matched to its clip. Blender itself keeps 255 bytes.
    /// </summary>
    public const int BlenderNameBytes = 63;

    /// <summary>
    /// Names that survive the glTF importer unchanged and stay unique. A name that fits is kept. A longer path loses leading
    /// folders until it fits (<c>models/heroes_staging/magician_v2/dmx/animation/ag2/weapon_stand_idle</c> becomes
    /// <c>heroes_staging/magician_v2/dmx/animation/ag2/weapon_stand_idle</c>). A name that still does not fit, or
    /// that would clash, is cut and given <c>~</c> plus a hash of the full name. Deterministic.
    /// </summary>
    /// <param name="dropFolders">Shorten by dropping leading <c>/</c> segments first (clip paths).</param>
    public static Dictionary<string, string> FitForBlender(IEnumerable<string> names, bool dropFolders = true)
    {
        var distinct = names.Distinct(StringComparer.Ordinal).ToList();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);

        // Names that already fit keep their spelling and are reserved first.
        foreach (var name in distinct.Where(static n => Bytes(n) <= BlenderNameBytes))
        {
            result[name] = name;
            used.Add(name);
        }

        foreach (var name in distinct.Where(static n => Bytes(n) > BlenderNameBytes))
        {
            var candidate = name;
            if (dropFolders)
            {
                var segments = name.Split('/');
                for (var i = 1; i < segments.Length && Bytes(candidate) > BlenderNameBytes; i++)
                {
                    candidate = string.Join('/', segments[i..]);
                }
            }

            if (Bytes(candidate) > BlenderNameBytes || used.Contains(candidate))
            {
                var tag = "~" + Fnv1a(name).ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
                candidate = CutToBytes(candidate, BlenderNameBytes - tag.Length) + tag;
            }

            result[name] = candidate;
            used.Add(candidate);
        }

        return result;
    }

    public static int Bytes(string name) => System.Text.Encoding.UTF8.GetByteCount(name);

    private static string CutToBytes(string text, int maxBytes)
    {
        var end = text.Length;
        while (end > 0 && Bytes(text[..end]) > maxBytes)
        {
            end--;
        }

        return text[..end];
    }

    private static uint Fnv1a(string text)
    {
        var hash = 2166136261;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(text))
        {
            hash = (hash ^ b) * 16777619;
        }

        return hash;
    }

    public static string GltfName(string clipPath)
    {
        var lastSlash = clipPath.LastIndexOf('/');
        var lastDot = clipPath.LastIndexOf('.');
        return lastDot > lastSlash ? clipPath[..lastDot] : clipPath;
    }

    public static string LeafName(string clipPath)
    {
        var gltfName = GltfName(clipPath);
        return gltfName[(gltfName.LastIndexOf('/') + 1)..];
    }
}
