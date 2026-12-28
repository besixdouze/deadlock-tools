using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2.Animations;
using DeadlockTools.Source2.Materials;
using DeadlockTools.Source2.Skeletons;
using DeadlockTools.Source2.Vpk;

namespace DeadlockTools.Source2.Models;

/// <summary>Reads what every model has, hero or prop: meshes, skeleton, clips and materials.</summary>
internal static class AssetReader
{
    /// <param name="clips">Finds the model's clips, and adds a warning when it should have some and has none.</param>
    /// <param name="weapon">Finds the weapon and the other held items among the model's meshes, and adds a warning when there should be a weapon.</param>
    public static HeroDetail Read(
        GameSession session,
        HeroSummary asset,
        Func<LoadedModel, List<string>, IReadOnlyList<ClipInfo>> clips,
        Func<LoadedModel, IReadOnlyList<BoneRef>, IReadOnlyList<ClipInfo>, List<string>, (WeaponResult Weapon, IReadOnlyList<WeaponPart> HeldItems)> weapon,
        IReadOnlyList<string> relatedModels,
        CancellationToken ct)
    {
        var path = asset.ModelPath ?? throw new AssetFailureException(FailureKind.BrokenRelationship, asset.Id, $"{asset.Id} names no model.");
        using var model = LoadedModel.Load(session, path);
        ct.ThrowIfCancellationRequested();

        var warnings = new List<string>(model.Warnings);
        var bones = SkeletonReader.Bones(model.Model);
        var found = clips(model, warnings);
        ct.ThrowIfCancellationRequested();

        var (weaponResult, heldItems) = weapon(model, bones, found, warnings);
        var materials = model.Meshes.SelectMany(static m => m.Materials).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(material => MaterialReader.Read(session, material, warnings))
            .ToList();

        return new HeroDetail(
            asset,
            bones.Count,
            SkeletonReader.Roots(model.Model),
            [.. model.Meshes.Select(static m => new MeshSummary(m.Index, m.Name, m.VisibleByDefault, m.Materials, m.BodyGroupChoices))],
            found,
            ClipReader.FindUnreferenced(found, session),
            weaponResult,
            materials,
            relatedModels,
            [.. model.Model.AnimGraph2References.Select(static r => r.GraphPath).Distinct(StringComparer.OrdinalIgnoreCase)],
            warnings,
            heldItems);
    }
}
