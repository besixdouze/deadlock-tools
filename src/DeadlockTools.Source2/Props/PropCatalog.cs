using DeadlockTools.Core;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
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
/// models in the ability, effect and hero folders are; the rest is scenery.
/// </summary>
public sealed class PropCatalog(GameSession session)
{
    public const string UnitsFile = "scripts/npc_units.vdata";
    public const string ItemsFile = "scripts/misc.vdata";

    private IReadOnlyList<PropSummary>? cached;

    /// <summary>Lists the model files the vdata names and pak01 holds. Reads no model, so it takes well under a second.</summary>
    public IReadOnlyList<PropSummary> List()
    {
        if (cached is not null)
        {
            return cached;
        }

        var text = Localization.Read(session, Localization.MainFile);
        var owners = new HeroOwners(new HeroCatalog(session).List());
        var records = new List<PropRecord>();
        foreach (var file in new[] { UnitsFile, ItemsFile })
        {
            records.AddRange(ReadRecords(file, text).Select(r => PropRules.Listed(r, owners)));
        }

        var listed = records.Select(static r => r.ModelPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var models = session.ListAll("vmdl").ToList();
        var ids = models.Select(PropRules.IdOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        records.AddRange(models.Where(p => !listed.Contains(p)).Select(p => PropRules.Unlisted(p, owners, ids)).OfType<PropRecord>());

        cached = PropRules.Name(records);
        return cached;
    }

    /// <summary>Finds a prop by its ID, its name in the list, or its model path.</summary>
    public PropSummary Find(string idOrName)
    {
        var props = List();
        var id = PropRules.IdOf(idOrName.Replace('\\', '/'));
        return props.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? props.FirstOrDefault(p => p.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase))
            ?? throw new AssetFailureException(FailureKind.BrokenRelationship, idOrName, $"No prop \"{idOrName}\". Run the props command with a word to search for.");
    }

    public HeroDetail Load(string idOrName, CancellationToken ct = default) => Load(Find(idOrName), ct);

    public HeroDetail Load(PropSummary prop, CancellationToken ct = default) =>
        AssetReader.Read(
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
        new(prop.Id, prop.Name, prop.NameIsOfficial, prop.ModelPath, DevelopmentState: null, Disabled: false, InDevelopment: false, WeaponAbility: null, Kind: AssetKind.Prop);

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
