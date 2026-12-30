using DeadlockTools.Core.Export;
using DeadlockTools.Core.Game;

namespace DeadlockTools.Core.Index;

/// <summary>What a game file is, from its compiled extension. A format list, not an asset list.</summary>
public enum ResourceKind
{
    Model,
    Mesh,
    Skeleton,
    Clip,
    AnimGraph,
    Material,
    Texture,
    Data,
    Particle,
    Sound,
    Interface,
    Other,
}

public static class ResourceKinds
{
    /// <summary>The kind of a VPK entry from its type name, e.g. <c>vmdl_c</c>.</summary>
    public static ResourceKind FromType(string typeName) => typeName.ToLowerInvariant() switch
    {
        "vmdl_c" => ResourceKind.Model,
        "vmesh_c" => ResourceKind.Mesh,
        "vnmskel_c" => ResourceKind.Skeleton,
        "vnmclip_c" or "vanim_c" => ResourceKind.Clip,
        "vnmgraph_c" or "vagrp_c" or "vnmvar_c" => ResourceKind.AnimGraph,
        "vmat_c" => ResourceKind.Material,
        "vtex_c" => ResourceKind.Texture,
        "vdata_c" or "txt" or "vrman_c" => ResourceKind.Data,
        "vpcf_c" => ResourceKind.Particle,
        "vsnd_c" or "vsndevts_c" or "vsndstck_c" or "vmix_c" => ResourceKind.Sound,
        "vxml_c" or "vcss_c" or "vjs_c" or "vsvg_c" or "vts_c" => ResourceKind.Interface,
        _ => ResourceKind.Other,
    };

    /// <summary>Path of the compiled entry for a resource path as resources reference it (adds <c>_c</c>).</summary>
    public static string Compiled(string path) =>
        path.EndsWith("_c", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? path : path + "_c";
}

/// <summary>One file in the game archive, as the VPK directory describes it. CRC32 and size come from the directory, so no file is read.</summary>
public readonly record struct IndexEntry(string Path, string Type, uint Crc32, uint Size, ushort Archive)
{
    public ResourceKind Kind => ResourceKinds.FromType(Type);
}

/// <summary>A pak01 file on disk, to tell which archives a patch rewrote.</summary>
public sealed record ArchiveFile(string Name, long Size, DateTime LastWriteUtc);

public enum ChangeKind
{
    Added,
    Removed,
    Modified,
}

public sealed record EntryChange(string Path, ResourceKind Kind, ChangeKind Change, uint? OldCrc, uint? NewCrc);

/// <summary>What the index knows about a hero after the last scan. Names, counts and paths only, never game content.</summary>
/// <param name="Things">What the hero carries, for the Props page. Null when an older version of the app read the hero.</param>
public sealed record IndexedHero(
    string Id,
    string Name,
    string? Model,
    bool Released,
    int Bones,
    int Clips,
    string Weapon,
    string WeaponConfidence,
    int Warnings,
    string? Error,
    DateTime IndexedUtc,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<Props.HeroThing>? Things = null);

/// <param name="What">Plain-language summary, e.g. "3 clips modified, model modified".</param>
public sealed record HeroChange(string HeroId, string Name, string What);

/// <summary>The result of one refresh: what the patch changed, for the "What changed" page and patch-report.md.</summary>
public sealed record IndexDiff(
    long RefreshId,
    int? FromBuild,
    int ToBuild,
    DateTime ScannedUtc,
    bool FirstScan,
    int EntryCount,
    IReadOnlyList<EntryChange> Changes,
    IReadOnlyList<string> ChangedArchives,
    IReadOnlyList<HeroChange> Heroes,
    int HeroesReindexed,
    TimeSpan Elapsed)
{
    public bool HasChanges => Changes.Count > 0 || Heroes.Count > 0 || ChangedArchives.Count > 0;

    public IEnumerable<(ResourceKind Kind, int Added, int Removed, int Modified)> CountsByKind() =>
        Changes.GroupBy(static c => c.Kind)
            .OrderBy(static g => g.Key)
            .Select(static g => (g.Key, g.Count(static c => c.Change == ChangeKind.Added), g.Count(static c => c.Change == ChangeKind.Removed), g.Count(static c => c.Change == ChangeKind.Modified)));
}

/// <summary>The local asset database. Refreshing re-reads only what the patch changed.</summary>
public interface IAssetIndex
{
    Task<IndexDiff> RefreshAsync(GameInstall game, IProgress<JobProgress> progress, CancellationToken ct);
}
