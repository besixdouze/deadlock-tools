using System.Numerics;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Source2.Vpk;
using ValveKeyValue;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.ResourceTypes.ModelData;
using ValveResourceFormat.Serialization.KeyValues;
using ValveResourceFormat.Utils;

namespace DeadlockTools.Source2.Maps;

/// <summary>What a piece of the map is, so that it can be hidden as a group after the import.</summary>
internal enum MapLayerKind
{
    Scenery,

    /// <summary>Decals: graffiti, dirt, posters. They lie on the surfaces under them.</summary>
    Decals,

    /// <summary>Boxes and statues that players break. The game places them as things, not as scenery.</summary>
    Breakables,

    /// <summary>The skyline and the clouds around and above the map.</summary>
    Backdrop,
}

/// <summary>One draw call of an aggregate, the way the game stores nearly all static scenery.</summary>
/// <param name="Tint">Linear.</param>
internal readonly record struct AggregatePiece(int DrawCall, Matrix4x4 Transform, Vector3 Tint);

/// <summary>A place a model is drawn at: either some of its draw calls each with their own transform, or the whole model.</summary>
internal sealed class MapPlacement
{
    /// <summary>Null when the whole model is placed.</summary>
    public IReadOnlyList<AggregatePiece>? Pieces { get; init; }

    public Matrix4x4 Transform { get; init; } = Matrix4x4.Identity;

    /// <summary>Linear.</summary>
    public Vector3 Tint { get; init; } = Vector3.One;

    public string? Skin { get; init; }

    public WorldNode.MaterialOverride[] MaterialOverrides { get; init; } = [];

    public bool Breakable { get; init; }
}

/// <summary>A model file and everywhere the map puts it.</summary>
internal sealed record MapModel(string Path, List<MapPlacement> Placements);

/// <summary>
/// Reads where a map puts its models: the world nodes (scenery the map compiler built, at its highest detail) and the
/// entities that show a model. How the fields fit together follows ValveResourceFormat's world exporter and renderer.
/// </summary>
internal static class MapReader
{
    private const string BreakableItemsFile = "scripts/misc.vdata";

    /// <summary>Models that are only a carrier for an effect: glows, fog planes, smoke. Without the effect they are flat cards.</summary>
    private static readonly string[] EffectFolders = ["models/effects/", "models/particle/"];

    public static List<MapModel> Read(MapArchive archive, List<string> warnings, CancellationToken ct)
    {
        var models = new Dictionary<string, MapModel>(StringComparer.OrdinalIgnoreCase);
        void Place(string path, MapPlacement placement)
        {
            if (!models.TryGetValue(path, out var model))
            {
                models[path] = model = new MapModel(path, []);
            }

            model.Placements.Add(placement);
        }

        using var worldResource = archive.Load(MapArchive.WorldFile(archive.Map.Id));
        if (worldResource.DataBlock is not World world)
        {
            throw new AssetFailureException(FailureKind.UnsupportedFormat, archive.Map.Id, $"{archive.Map.Id} did not load as a world.");
        }

        foreach (var name in world.GetWorldNodeNames())
        {
            ct.ThrowIfCancellationRequested();
            using var resource = archive.Load(name + ".vwnod");
            ReadNode((WorldNode)resource.DataBlock!, Place);
        }

        var breakables = new Lazy<Dictionary<string, string>>(() => ReadBreakableModels(archive));
        foreach (var name in world.GetEntityLumpNames())
        {
            ct.ThrowIfCancellationRequested();
            using var resource = archive.Load(name);
            ReadEntities((EntityLump)resource.DataBlock!, archive, breakables, Place, warnings);
        }

        return [.. models.Values.OrderBy(static m => m.Path, StringComparer.OrdinalIgnoreCase)];
    }

    private static void ReadNode(WorldNode node, Action<string, MapPlacement> place)
    {
        var overrides = node.MaterialOverrides.ToLookup(static o => o.SceneObjectIndex);
        for (var i = 0; i < node.SceneObjects.Count; i++)
        {
            var sceneObject = node.SceneObjects[i];
            var model = sceneObject.GetStringProperty("m_renderableModel");
            if (string.IsNullOrEmpty(model) || IsEffect(model))
            {
                continue;
            }

            // A colour of all zeros is how the compiler writes "none".
            var tint = sceneObject.GetSubCollection("m_vTintColor").ToVector4();
            place(model, new MapPlacement
            {
                Transform = sceneObject.GetArray("m_vTransform").ToMatrix4x4(),
                Tint = tint == Vector4.Zero ? Vector3.One : ColorSpace.SrgbGammaToLinear(tint.AsVector3()),
                Skin = SkinName(sceneObject.GetStringProperty("m_skin")),
                MaterialOverrides = [.. overrides[(uint)i]],
            });
        }

        foreach (var aggregate in node.AggregateSceneObjects)
        {
            var model = aggregate.GetStringProperty("m_renderableModel");
            if (!string.IsNullOrEmpty(model))
            {
                place(model, new MapPlacement { Pieces = ReadAggregate(aggregate) });
            }
        }

        foreach (var data in node.ClutterSceneObjects)
        {
            var clutter = new WorldNode.ClutterSceneObject(data);
            for (var i = 0; i < clutter.InstancePositions.Length; i++)
            {
                place(clutter.RenderableModel, new MapPlacement { Transform = clutter.GetInstanceTransform(i), Skin = SkinName(clutter.MaterialGroup) });
            }
        }
    }

    /// <summary>The pieces of an aggregate at their highest detail. Detail levels count per setup, not per aggregate.</summary>
    private static List<AggregatePiece> ReadAggregate(KVObject aggregate)
    {
        var fragments = aggregate.GetArray("m_aggregateMeshes");
        var transforms = aggregate.GetArray("m_fragmentTransforms");

        var masks = new Dictionary<int, uint>();
        foreach (var fragment in fragments)
        {
            var setup = fragment.GetInt32Property("m_nLODSetupIndex", -1);
            masks[setup] = masks.GetValueOrDefault(setup) | fragment.GetUInt32Property("m_nLODGroupMask");
        }

        var pieces = new List<AggregatePiece>(fragments.Count);
        var nextTransform = 0;
        foreach (var fragment in fragments)
        {
            // Transforms are stored only for the fragments that have one, in order: take it before anything is skipped.
            var transform = fragment.GetBooleanProperty("m_bHasTransform") ? transforms[nextTransform++].ToMatrix4x4() : Matrix4x4.Identity;
            var setup = fragment.GetInt32Property("m_nLODSetupIndex", -1);
            if (transform.GetDeterminant() == 0f || !ModelLodInfo.IsInLowestSetLevel(fragment.GetUInt32Property("m_nLODGroupMask"), masks[setup]))
            {
                continue;
            }

            var tint = fragment.ContainsKey("m_vTintColor") ? fragment.GetSubCollection("m_vTintColor").ToVector3() / 255f : Vector3.One;
            pieces.Add(new AggregatePiece(fragment.GetInt32Property("m_nDrawCallIndex"), transform, ColorSpace.SrgbGammaToLinear(tint)));
        }

        return pieces;
    }

    /// <summary>The ground the game's minimap shows, or null for a map without one.</summary>
    public static (Vector3 Low, Vector3 High)? MinimapCorners(MapArchive archive)
    {
        using var resource = archive.Load(MapArchive.WorldFile(archive.Map.Id));
        var corners = new List<Vector3>();
        foreach (var name in ((World)resource.DataBlock!).GetEntityLumpNames())
        {
            using var lump = archive.TryLoad(name);
            if (lump is not null)
            {
                corners.AddRange(EntityLumpTraversal.EnumerateEntities((EntityLump)lump.DataBlock!, archive.Loader, Matrix4x4.Identity)
                    .Where(static e => e.Entity.GetStringProperty("classname") == "citadel_minimap_boundary")
                    .Select(static e => (EntityTransformHelper.ToTransformationMatrix(e.Entity) * e.ParentTransform).Translation));
            }
        }

        return corners.Count < 2 ? null : (corners.Aggregate(Vector3.Min), corners.Aggregate(Vector3.Max));
    }

    private static void ReadEntities(EntityLump lump, MapArchive archive, Lazy<Dictionary<string, string>> breakables, Action<string, MapPlacement> place, List<string> warnings)
    {
        var missing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (entity, parent, _) in EntityLumpTraversal.EnumerateEntities(lump, archive.Loader, Matrix4x4.Identity))
        {
            var model = entity.GetStringProperty("model");
            var breakable = false;
            if (string.IsNullOrEmpty(model) && entity.GetStringProperty("subclass_name") is { Length: > 0 } subclass)
            {
                breakable = breakables.Value.TryGetValue(subclass, out model);
                if (!breakable && entity.GetStringProperty("classname") == "citadel_breakable_prop" && missing.Add(subclass))
                {
                    warnings.Add($"The map places \"{subclass}\", which names no model; it is left out.");
                }
            }

            // Some things are faded out until the game shows them; drawn solid they would be wrong.
            if (string.IsNullOrEmpty(model) || IsEffect(model) || entity.GetRenderTint() is not { W: >= 0.999f } tint)
            {
                continue;
            }

            place(model, new MapPlacement
            {
                Transform = EntityTransformHelper.ToTransformationMatrix(entity) * parent,
                Tint = ColorSpace.SrgbGammaToLinear(tint.AsVector3()),
                Skin = SkinName(entity.GetStringProperty("skin")),
                Breakable = breakable,
            });
        }
    }

    /// <summary>Which model each kind of breakable has. The map names the kind only; misc.vdata names the model.</summary>
    private static Dictionary<string, string> ReadBreakableModels(MapArchive archive)
    {
        using var resource = archive.Load(BreakableItemsFile);
        if (resource.DataBlock is not BinaryKV3 kv3)
        {
            throw new AssetFailureException(FailureKind.UnsupportedFormat, BreakableItemsFile, $"{BreakableItemsFile} is not a KeyValues3 file any more.");
        }

        var models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, record) in kv3.Data.Root.Children)
        {
            if (record.IsCollection && record.GetStringProperty("m_hModel") is { Length: > 0 } model)
            {
                models[name] = model;
            }
        }

        return models;
    }

    private static bool IsEffect(string model) => EffectFolders.Any(f => model.StartsWith(f, StringComparison.OrdinalIgnoreCase));

    private static string? SkinName(string? skin) => skin is null or "" or "0" or "default" ? null : skin;
}
