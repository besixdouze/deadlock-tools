using DeadlockTools.Core;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Index;
using DeadlockTools.Core.Props;
using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2.Animations;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Models;
using DeadlockTools.Source2.Vpk;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;

namespace DeadlockTools.Source2.Props;

/// <summary>
/// Every model the game has besides the heroes. The unit and item lists (scripts/npc_units.vdata, scripts/misc.vdata)
/// say which are creatures, troopers, crates and pickups, and what the game calls them; the hero list says whose the
/// models in the ability, effect and hero folders are; the rest is scenery. What heroes carry is cut out of their models.
/// </summary>
public sealed class PropCatalog(GameSession session, OverridesFile? overrides = null)
{
    public const string UnitsFile = "scripts/npc_units.vdata";
    public const string ItemsFile = "scripts/misc.vdata";
    private const string HeroTextFile = "resource/localization/citadel_heroes/citadel_heroes_english.txt";

    private readonly HeroCatalog heroes = new(session, overrides);
    private IReadOnlyList<IndexedHero> indexed = [];
    private Dictionary<string, string>? heroText;
    private IReadOnlyList<PropSummary>? cached;

    /// <summary>
    /// Puts what heroes carry into the list. Finding it out takes reading every hero's model, about ten seconds, so the
    /// list takes it from the index and is without it until there is one.
    /// </summary>
    public void UseIndex(IEnumerable<IndexedHero> heroes)
    {
        indexed = [.. heroes.Where(static h => h.Released && h.Things is { Count: > 0 })];
        cached = null;
    }

    /// <summary>Lists the model files the vdata names and pak01 holds. Reads no model, so it takes well under a second.</summary>
    public IReadOnlyList<PropSummary> List()
    {
        if (cached is not null)
        {
            return cached;
        }

        var text = Localization.Read(session, Localization.MainFile);
        var owners = new HeroOwners(heroes.List());
        var records = new List<PropRecord>();
        foreach (var file in new[] { UnitsFile, ItemsFile })
        {
            records.AddRange(ReadRecords(file, text).Select(r => PropRules.Listed(r, owners)));
        }

        var listed = records.Select(static r => r.ModelPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var models = session.ListAll("vmdl").ToList();
        var ids = models.Select(PropRules.IdOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        records.AddRange(models.Where(p => !listed.Contains(p)).Select(p => PropRules.Unlisted(p, owners, ids)).OfType<PropRecord>());

        var carried = indexed.Where(h => h.Model is not null && session.ExistsCompiled(h.Model))
            .SelectMany(h => h.Things!.Select(t => PropRules.Carried(h.Id, h.Name, h.Model!, t, WeaponName(h.Id))))
            .ToList();
        cached = PropRules.Name(records, carried);
        return cached;
    }

    /// <summary>What the game calls a hero's weapon: <c>Censure &amp; Penance</c> for <c>hero_haze</c>.</summary>
    private string? WeaponName(string heroId) =>
        (heroText ??= Localization.Read(session, HeroTextFile)).GetValueOrDefault($"citadel_weapon_{HeroRules.Word(heroId)}_set");

    /// <summary>Finds a prop by its ID, its name in the list, or its model path.</summary>
    public PropSummary Find(string idOrName) => TryFind(idOrName)
            ?? throw new AssetFailureException(FailureKind.BrokenRelationship, idOrName, $"No prop \"{idOrName}\". Run the props command with a word to search for.");

    /// <summary>
    /// <see cref="Find"/>, or null when there is no such prop. An ID that names a thing a hero carries is looked up in the
    /// hero itself when the list does not have it yet.
    /// </summary>
    public PropSummary? TryFind(string idOrName)
    {
        var props = List();
        var id = PropRules.IdOf(idOrName.Replace('\\', '/'));
        if (props.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } listed)
        {
            return listed;
        }

        if (PropRules.CutOutOf(id) is { } cut && heroes.List()
            .Where(h => h.ModelPath is not null && PropRules.IdOf(h.ModelPath).Equals(cut.ModelId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(static h => h.IsReleased).FirstOrDefault() is { } hero)
        {
            var thing = HeroThings.Of(heroes.Load(hero.Id)).FirstOrDefault(t => t.Key.Equals(cut.Thing, StringComparison.OrdinalIgnoreCase));
            return thing is null ? null : Carried(hero, thing);
        }

        return props.FirstOrDefault(p => p.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));
    }

    public HeroDetail Load(string idOrName, CancellationToken ct = default) => Load(Find(idOrName), ct);

    private PropSummary Carried(HeroSummary hero, HeroThing thing) => PropRules.Carried(hero.Id, hero.Name, hero.ModelPath!, thing, WeaponName(hero.Id));

    public HeroDetail Load(PropSummary prop, CancellationToken ct = default) =>
        prop.CutOut is { } cut ? heroes.LoadThing(cut.HeroId, PropRules.CutOutOf(prop.Id)!.Value.Thing, (hero, thing) => AsAsset(Carried(hero, thing)), ct) : AssetReader.Read(
            session,
            AsAsset(prop),
            (model, warnings) =>
            {
                var clips = ClipReader.ReadGraphClips(model.Model, session, warnings);
                return clips.Count > 0 ? clips : ClipReader.ReadSequences(model.Model, session);
            },
            static (_, _, _, _) => (WeaponResult.None("Props have no weapon."), []),
            relatedModels: [],
            ct);

    /// <summary>The prop as the hero screens and the exporter take it.</summary>
    public static HeroSummary AsAsset(PropSummary prop) =>
        new(prop.Id, prop.Name, prop.NameIsOfficial, prop.ModelPath, DevelopmentState: null, Disabled: false, InDevelopment: false, WeaponAbility: null, Kind: AssetKind.Prop,
            Note: prop.CutOut is not { } cut ? null : cut.GameName is { } called ? $"{called}, cut out of {cut.HeroName}'s model" : $"Cut out of {cut.HeroName}'s model");

    private IEnumerable<PropRecord> ReadRecords(string file, Dictionary<string, string> text)
    {
        using var resource = session.LoadCompiled(file);
        if (resource.DataBlock is not BinaryKV3 kv3)
        {
            throw new AssetFailureException(FailureKind.UnsupportedFormat, file, $"{file} is not a KeyValues3 file any more.");
        }

        foreach (var (key, record) in kv3.Data.Root.Children)
        {
            if (!record.IsCollection)
            {
                continue;
            }

            var kind = PropRules.KindOf(record.GetStringProperty("_class") ?? "", key);
            var token = record.GetStringProperty("m_sLocUnitName")?.TrimStart('#');
            var name = string.IsNullOrEmpty(token) ? null : text.GetValueOrDefault(token);
            foreach (var (_, value) in record.Children)
            {
                // Which field holds the model differs by class (m_sModelName, m_hModel, m_sAmberModelName, ...); its
                // value always is a .vmdl path. Some records name a model that did not ship, or the empty one.
                if (!value.IsCollection && !value.IsArray && value.ToString() is { } path && path.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase) &&
                    !path.EndsWith("/null.vmdl", StringComparison.OrdinalIgnoreCase) && session.ExistsCompiled(path))
                {
                    yield return new PropRecord(path, kind, name);
                }
            }
        }
    }
}
