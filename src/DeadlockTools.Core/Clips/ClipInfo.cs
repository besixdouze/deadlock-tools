namespace DeadlockTools.Core.Clips;

/// <summary>An animation clip reached through the hero's animation graphs.</summary>
/// <param name="Path">Full resource path, e.g. <c>models/heroes_staging/haze/clips/weapon_stand_idle.vnmclip</c>. Clips are identified by this.</param>
/// <param name="Frames">Number of frame samples; the clip spans <c>Frames - 1</c> intervals.</param>
/// <param name="Duration">Seconds.</param>
/// <param name="Additive">AnimationBase.IsAdditive. Never guessed from the name.</param>
/// <param name="Skeleton">The skeleton the clip was authored on.</param>
/// <param name="Loaded">False when the graph references the clip but the file could not be read.</param>
public sealed record ClipInfo(string Path, int Frames, float Fps, float Duration, bool Additive, string Skeleton, bool Loaded)
{
    public const string Extension = ".vnmclip";

    /// <summary>Leaf name without extension, e.g. <c>weapon_stand_idle</c>. Leaf names can repeat across folders.</summary>
    public string Name => ClipNames.LeafName(Path);

    /// <summary>The animation name in the exported glTF: the path without its final extension.</summary>
    public string GltfName => ClipNames.GltfName(Path);

    public string Group => ClipGrouper.GroupOf(Name);
}

public static class ClipNames
{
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
