using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Props;
using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2.Animations;
using DeadlockTools.Source2.Models;
using DeadlockTools.Source2.Skeletons;
using DeadlockTools.Source2.Vpk;
using DeadlockTools.Source2.Weapons;

namespace DeadlockTools.Source2.Heroes;

/// <summary>Heroes as the game files describe them. Nothing here is hardcoded per hero; overrides.json corrects the data.</summary>
public sealed class HeroCatalog(GameSession session, OverridesFile? overrides = null) : IHeroCatalog
{
    private IReadOnlyList<HeroSummary>? cached;

    public Task<IReadOnlyList<HeroSummary>> ListAsync(CancellationToken ct) => Task.Run(List, ct);

    public Task<HeroDetail> LoadAsync(string heroId, CancellationToken ct) => Task.Run(() => Load(heroId, ct), ct);

    public IReadOnlyList<HeroSummary> List()
    {
        if (cached is not null)
        {
            return cached;
        }

        var backgrounds = HeroBackgrounds.Read(session);
        ArtProblem = backgrounds.Problem;
        var heroes = HeroRecordReader.Read(session, backgrounds);
        cached = [.. heroes.Select(ApplyOverrides)];
        return cached;
    }

    /// <summary>Why heroes have no background art, when the game's hero background stylesheet could not be read.</summary>
    public string? ArtProblem { get; private set; }

    public HeroSummary Find(string heroIdOrName)
    {
        var heroes = List();
        var match = heroes.FirstOrDefault(h => h.Id.Equals(heroIdOrName, StringComparison.OrdinalIgnoreCase))
            ?? heroes.FirstOrDefault(h => h.Id.Equals(HeroRecordReader.HeroKeyPrefix + heroIdOrName, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            var byName = heroes.Where(h => h.Name.Equals(heroIdOrName, StringComparison.OrdinalIgnoreCase)).ToList();
            match = byName.Count == 1 ? byName[0] : null;
        }

        return match ?? throw new AssetFailureException(FailureKind.BrokenRelationship, HeroRecordReader.HeroesFile,
            $"No hero record \"{heroIdOrName}\" in {HeroRecordReader.HeroesFile}. Run the heroes command for the list.");
    }

    public HeroDetail Load(string heroId, CancellationToken ct = default) => Load(heroId, null, ct);

    /// <summary>One thing the hero carries, as if it were a model of its own.</summary>
    /// <param name="key">The <see cref="HeroThing.Key"/>.</param>
    /// <param name="asProp">Gives it its name and ID.</param>
    internal HeroDetail LoadThing(string heroId, string key, Func<HeroSummary, HeroThing, HeroSummary> asProp, CancellationToken ct) => Load(heroId, hero =>
    {
        var thing = HeroThings.Of(hero).FirstOrDefault(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?? throw new AssetFailureException(FailureKind.BrokenRelationship, hero.Hero.ModelPath ?? heroId, $"{hero.Hero.Name} carries no \"{key}\" in this build of the game.");
        return (asProp(hero.Hero, thing), thing);
    }, ct);

    private HeroDetail Load(string heroId, Func<HeroDetail, (HeroSummary Asset, HeroThing Thing)>? cut, CancellationToken ct)
    {
        var hero = Find(heroId);
        if (hero.ModelPath is null)
        {
            throw new AssetFailureException(FailureKind.BrokenRelationship, HeroRecordReader.HeroesFile, $"{hero.Id} has no m_strModelName.");
        }

        return AssetReader.Read(session, hero, ReadClips, FindWeapon, FindRelatedModels(hero.ModelPath), ct, cut);

        IReadOnlyList<ClipInfo> ReadClips(LoadedModel model, List<string> warnings)
        {
            var clips = ClipReader.ReadGraphClips(model.Model, session, warnings);
            if (clips.Count == 0)
            {
                warnings.Add(model.Model.AnimGraph2References.Count == 0
                    ? "The model references no animation graph, so no clips were found."
                    : "The animation graphs reference no clips.");
            }

            return clips;
        }

        (WeaponResult, IReadOnlyList<WeaponPart>) FindWeapon(LoadedModel model, IReadOnlyList<BoneRef> bones, IReadOnlyList<ClipInfo> clips, List<string> warnings)
        {
            var meshes = SkinWeightReader.Read(model);
            var weapon = WeaponDetector.Detect(bones, meshes, SkinWeightReader.Attachments(model), overrides?.For(hero.Id)?.WeaponMeshes);
            if (weapon.Confidence == WeaponConfidence.NotFound)
            {
                warnings.Add($"Weapon not found: {weapon.Explanation}");
            }

            return (weapon, HeldItems.Find(meshes, weapon.Parts, Rises(model, meshes, clips, warnings), overrides?.For(hero.Id)?.HeldItems));
        }

        // How far each section climbs from the A pose to the hero's stance: the weapon and other held items lie at the feet in the A pose.
        List<SectionRise> Rises(LoadedModel model, IReadOnlyList<MeshWeights> meshes, IReadOnlyList<ClipInfo> clips, List<string> warnings)
        {
            if (StartClip.Choose(clips, DefaultClipOverride(hero.Id)) is not { } start)
            {
                return [];
            }

            if (PoseReader.FirstFrame(session, model.Model, start.Path) is not { } stance)
            {
                warnings.Add($"The pose of {start.Path} could not be read, so items the hero holds besides the weapon were not looked for.");
                return [];
            }

            return HeldItems.Rises(meshes, PoseReader.BindPose(model.Model), stance);
        }
    }

    /// <summary>
    /// Separate weapon models beside the hero model, such as abrams_gun.vmdl. Listed only: whether the game
    /// attaches them is not known, so they are never attached automatically.
    /// </summary>
    private List<string> FindRelatedModels(string modelPath)
    {
        var folder = modelPath[..Math.Max(0, modelPath.LastIndexOf('/'))];
        string[] hints = ["gun", "weapon", "rifle", "pistol", "bow", "sword", "blade"];

        return [.. session.ListFolder(folder, "vmdl")
            .Where(p => !p.Equals(modelPath, StringComparison.OrdinalIgnoreCase))
            .Where(p => WeaponDetector.NameTokens(p).Any(t => hints.Contains(t)))
            .Order(StringComparer.Ordinal)];
    }

    private HeroSummary ApplyOverrides(HeroSummary hero)
    {
        var o = overrides?.For(hero.Id);
        return o?.DisplayName is { Length: > 0 } name ? hero with { Name = name } : hero;
    }

    /// <summary>Whether overrides.json hides this hero from lists.</summary>
    public bool IsHidden(string heroId) => overrides?.For(heroId)?.Hidden ?? false;

    /// <summary>The start clip forced by overrides.json, if any.</summary>
    public string? DefaultClipOverride(string heroId) => overrides?.For(heroId)?.DefaultClip;
}
