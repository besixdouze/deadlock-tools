namespace DeadlockTools.Core;

/// <summary>What an export package holds. The manifest writes it as <c>kind</c>; a package without one is a hero.</summary>
public enum AssetKind
{
    Hero,

    /// <summary>A creature, trooper, crate, pickup or piece of scenery: one model, with or without a skeleton.</summary>
    Prop,

    /// <summary>A map's geometry: many meshes, no skeleton and no clips.</summary>
    Map,
}
