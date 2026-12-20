using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2.Animations;
using DeadlockTools.Source2.Materials;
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

    public HeroDetail Load(string heroId, CancellationToken ct = default)
    {
        var hero = Find(heroId);
        if (hero.ModelPath is null)
        {
            throw new AssetFailureException(FailureKind.BrokenRelationship, HeroRecordReader.HeroesFile, $"{hero.Id} has no m_strModelName.");
        }

        using var model = LoadedModel.Load(session, hero.ModelPath);
        ct.ThrowIfCancellationRequested();

        var warnings = new List<string>(model.Warnings);
        var bones = SkeletonReader.Bones(model.Model);
        var clips = ClipReader.ReadGraphClips(model.Model, session, warnings);
        ct.ThrowIfCancellationRequested();

        var weapon = WeaponDetector.Detect(bones, SkinWeightReader.Read(model), SkinWeightReader.Attachments(model), overrides?.For(hero.Id)?.WeaponMeshes);
        if (weapon.Confidence == WeaponConfidence.NotFound)
        {
            warnings.Add($"Weapon not found: {weapon.Explanation}");
        }

        var materials = model.Meshes.SelectMany(static m => m.Materials).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => MaterialReader.Read(session, path, warnings))
            .ToList();

        if (clips.Count == 0)
        {
            warnings.Add(model.Model.AnimGraph2References.Count == 0
                ? "The model references no animation graph, so no clips were found."
                : "The animation graphs reference no clips.");
        }

        return new HeroDetail(
            hero,
            bones.Count,
            SkeletonReader.Roots(model.Model),
            [.. model.Meshes.Select(static m => new MeshSummary(m.Index, m.Name, m.VisibleByDefault, m.Materials, m.BodyGroupChoices))],
            clips,
            ClipReader.FindUnreferenced(clips, session),
            weapon,
            materials,
            FindRelatedModels(hero.ModelPath),
            [.. model.Model.AnimGraph2References.Select(static r => r.GraphPath)],
            warnings);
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
