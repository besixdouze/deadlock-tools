using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Props;
using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2.Animations;
using DeadlockTools.Source2.Materials;
using DeadlockTools.Source2.Skeletons;
using DeadlockTools.Source2.Vpk;
using DeadlockTools.Source2.Weapons;

namespace DeadlockTools.Source2.Models;

/// <summary>Reads what every model has, hero or prop: meshes, skeleton, clips and materials.</summary>
internal static class AssetReader
{
    /// <param name="clips">Finds the model's clips, and adds a warning when it should have some and has none.</param>
    /// <param name="cut">Chooses one thing of the hero to keep, under a name of its own. Null: the whole model.</param>
    /// <param name="weapon">Finds the weapon and the other held items among the model's meshes, and adds a warning when there should be a weapon.</param>
    public static HeroDetail Read(
        GameSession session,
        HeroSummary asset,
        Func<LoadedModel, List<string>, IReadOnlyList<ClipInfo>> clips,
        Func<LoadedModel, IReadOnlyList<BoneRef>, IReadOnlyList<ClipInfo>, List<string>, (WeaponResult Weapon, IReadOnlyList<WeaponPart> HeldItems)> weapon,
        IReadOnlyList<string> relatedModels,
        CancellationToken ct,
        Func<HeroDetail, (HeroSummary Asset, HeroThing Thing)>? cut = null)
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

        var detail = new HeroDetail(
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
        return cut is null ? detail : Cut(model, bones, detail, cut(detail));
    }

    /// <summary>The hero's clips and only the thing's own meshes, materials and bones.</summary>
    private static HeroDetail Cut(LoadedModel model, List<BoneRef> bones, HeroDetail hero, (HeroSummary Asset, HeroThing Thing) chosen)
    {
        var parts = chosen.Thing.Parts;
        var meshes = hero.Meshes
            .Select(m => m with { VisibleByDefault = true, Materials = [.. m.Materials.Where(material => parts.Any(p => p.Has(m.Name, material)))] })
            .Where(static m => m.Materials.Count > 0)
            .ToList();
        var names = meshes.Select(static m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // The bones that move it, and those they hang from.
        var kept = new HashSet<int>();
        foreach (var bone in SkinWeightReader.Read(model, m => names.Contains(m.Name))
            .SelectMany(m => m.Sections.Where(s => parts.Any(p => p.Has(m.MeshName, s.Material))))
            .SelectMany(static s => s.WeightByBone).Where(static w => w.Value > 0).Select(static w => w.Key))
        {
            for (var at = bone; at >= 0 && at < bones.Count && kept.Add(at); at = bones[at].Parent)
            {
            }
        }

        return hero with
        {
            Hero = chosen.Asset,
            BoneCount = kept.Count,
            RootBones = [.. kept.Where(b => bones[b].Parent < 0).Order().Select(b => bones[b].Name)],
            Meshes = meshes,
            UnreferencedClipPaths = [],
            Weapon = WeaponResult.None("Props have no weapon."),
            HeldItems = [],
            Materials = [.. hero.Materials.Where(m => meshes.Any(x => x.Materials.Contains(m.Path, StringComparer.OrdinalIgnoreCase)))],
            RelatedModels = [],
            OnlyParts = parts,
        };
    }
}
