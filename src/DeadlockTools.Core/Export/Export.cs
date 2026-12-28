namespace DeadlockTools.Core.Export;

/// <summary>A real step of a long job, e.g. "Textures", 14 of 31. No fake percentages.</summary>
public readonly record struct JobProgress(string Step, int? Current = null, int? Total = null)
{
    public override string ToString() => Current is { } c && Total is { } t ? $"{Step} {c} of {t}" : Step;
}

/// <param name="HeroId">e.g. <c>hero_haze</c>, or a prop's or map's ID when <paramref name="Kind"/> says so.</param>
/// <param name="Clips">Clip leaf names or full paths. Empty means every graph clip, unless <paramref name="NoClips"/> is set.</param>
/// <param name="OutputFolder">The package is written to a new folder inside this one.</param>
/// <param name="IncludeHiddenMeshes">Also export body-group alternatives the game hides by default.</param>
/// <param name="KeepEveryFrame">Turns off keyframe reduction.</param>
/// <param name="Overwrite">Replace an existing package folder of the same name.</param>
/// <param name="StartPose">What Blender shows after import: the rest (A) pose, or the start clip playing.</param>
/// <param name="RestPoseWeapon">The weapon and the other held items in the rest pose, where the game often leaves them at the hero's feet.</param>
/// <param name="NoClips">Export the model alone, although it may have clips.</param>
/// <param name="TextureSize">Maps only: the longest side of their pictures in pixels, or 0 for the game's own size.</param>
/// <param name="Squares">Maps only: export what stands in these squares, without the backdrop. Null is the whole map.</param>
public sealed record ExportRequest(
    string HeroId,
    IReadOnlyList<string> Clips,
    string OutputFolder,
    bool IncludeHiddenMeshes = false,
    bool KeepEveryFrame = false,
    bool Overwrite = false,
    StartPose StartPose = StartPose.Rest,
    RestPoseWeapon RestPoseWeapon = RestPoseWeapon.Hidden,
    AssetKind Kind = AssetKind.Hero,
    bool NoClips = false,
    int TextureSize = Maps.MapRules.DefaultTextureSize,
    IReadOnlySet<Maps.MapSquare>? Squares = null);

/// <summary>What the Blender add-on shows right after importing a package.</summary>
public enum StartPose
{
    /// <summary>The bind pose, an A pose for nearly every hero, with no clip assigned.</summary>
    Rest,

    /// <summary>The start clip (the hero's idle), assigned and at its first frame.</summary>
    Clip,
}

/// <summary>
/// The weapon and the other held items (Abrams's book, Harrow's bag) in the rest pose. The game leaves many of them at
/// the feet or on the floor, so the add-on hides them in that pose by default and shows them again when a clip plays.
/// </summary>
public enum RestPoseWeapon
{
    Hidden,
    Shown,
}

/// <param name="PackageFolder">The finished package folder.</param>
/// <param name="TotalBytes">Size of every file in the package.</param>
public sealed record ExportResult(
    string PackageFolder,
    string ManifestPath,
    TimeSpan Elapsed,
    long TotalBytes,
    int FileCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// A destination. The first release writes a glTF package for Blender; the package is standard glTF 2.0 plus
/// manifest.json, so another destination can consume it or add its own target behind this interface.
/// </summary>
public interface IExportTarget
{
    string Id { get; }

    Task<ExportResult> ExportAsync(ExportRequest request, IProgress<JobProgress> progress, CancellationToken ct);
}
