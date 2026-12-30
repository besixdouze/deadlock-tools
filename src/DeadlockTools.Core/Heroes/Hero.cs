namespace DeadlockTools.Core.Heroes;

/// <summary>One record of scripts/heroes.vdata.</summary>
/// <param name="Id">Record key, e.g. <c>hero_haze</c>.</param>
/// <param name="Name">Display name from the localization file, or <see cref="Id"/> when it has none.</param>
/// <param name="ModelPath">m_strModelName, e.g. <c>models/heroes_staging/haze/haze.vmdl</c>.</param>
/// <param name="DevelopmentState">m_eHeroDevelopmentState, e.g. <c>EHeroDevState_Release</c>.</param>
/// <param name="WeaponAbility">m_mapBoundAbilities.ESlot_Weapon_Primary, e.g. <c>citadel_weapon_haze_set</c>.</param>
/// <param name="CardImage">
/// m_strIconHeroCard as a compiled resource path, e.g. <c>panorama/images/heroes/haze_card_psd.vtex</c>.
/// </param>
/// <param name="NameImage">
/// m_strLogoImageEnglish, the hand-lettered name, as a compiled resource path, e.g.
/// <c>panorama/images/heroes/hero_names/haze.vsvg</c>.
/// </param>
/// <param name="BackgroundImage">
/// The hero's background art as the game's hero background stylesheet assigns it (its default when the hero has no
/// rule), e.g. <c>panorama/images/heroes/backgrounds/haze_bg_psd.vtex</c>.
/// </param>
/// <param name="Kind">
/// A prop is shown and exported by the same screens as a hero, so it travels as one: its <see cref="Id"/> is then the
/// prop's, and the fields about cards, names and weapons are empty.
/// </param>
/// <param name="Note">Where a prop comes from, when its ID does not say it plainly.</param>
public sealed record HeroSummary(
    string Id,
    string Name,
    bool NameIsLocalized,
    string? ModelPath,
    string? DevelopmentState,
    bool Disabled,
    bool InDevelopment,
    string? WeaponAbility,
    string? CardImage = null,
    string? NameImage = null,
    string? BackgroundImage = null,
    AssetKind Kind = AssetKind.Hero,
    string? Note = null)
{
    public bool IsReleased => HeroRules.IsReleased(DevelopmentState, Disabled, InDevelopment);
}

public static class HeroRules
{
    public const string ReleasedState = "EHeroDevState_Release";

    /// <summary>What the ID of every hero starts with.</summary>
    public const string IdPrefix = "hero_";

    /// <summary>The word file names use for a hero: <c>haze</c> for <c>hero_haze</c>.</summary>
    public static string Word(string id) => (id.StartsWith(IdPrefix, StringComparison.OrdinalIgnoreCase) ? id[IdPrefix.Length..] : id).ToLowerInvariant();

    public static bool IsReleased(string? developmentState, bool disabled, bool inDevelopment) =>
        developmentState == ReleasedState && !disabled && !inDevelopment;
}

/// <summary>Everything the app shows about one hero, read with at most one animation frame decoded.</summary>
/// <param name="HeldItems">What the hero carries besides the weapon and the game leaves at the feet in the A pose.</param>
/// <param name="OnlyParts">Set for a thing cut out of the model: the rest of the model is not shown and not exported.</param>
public sealed record HeroDetail(
    HeroSummary Hero,
    int BoneCount,
    IReadOnlyList<string> RootBones,
    IReadOnlyList<MeshSummary> Meshes,
    IReadOnlyList<Clips.ClipInfo> Clips,
    IReadOnlyList<string> UnreferencedClipPaths,
    Weapons.WeaponResult Weapon,
    IReadOnlyList<MaterialSummary> Materials,
    IReadOnlyList<string> RelatedModels,
    IReadOnlyList<string> AnimationGraphs,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<Weapons.WeaponPart> HeldItems,
    IReadOnlyList<Weapons.WeaponPart>? OnlyParts = null);

/// <param name="Name">Mesh name as VRF reports it, e.g. <c>haze_gun_l</c>.</param>
/// <param name="VisibleByDefault">Whether the default mesh group mask shows it.</param>
public sealed record MeshSummary(int Index, string Name, bool VisibleByDefault, IReadOnlyList<string> Materials, IReadOnlyList<string> BodyGroupChoices);

/// <param name="Textures">Texture parameter name to texture path.</param>
public sealed record MaterialSummary(string Path, string Shader, IReadOnlyDictionary<string, string> Textures, bool Loaded);
