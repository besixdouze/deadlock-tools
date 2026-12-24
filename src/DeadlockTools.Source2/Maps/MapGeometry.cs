using System.Collections.Concurrent;
using System.Numerics;
using ValveKeyValue;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;
using VMesh = ValveResourceFormat.ResourceTypes.Mesh;

namespace DeadlockTools.Source2.Maps;

/// <summary>One glTF material: a layer of a game material, or for painted surfaces one shade of the paint.</summary>
/// <param name="Layer">0 is the first layer.</param>
/// <param name="Roughness">Painted roughness, metalness and glow, in steps; -1 where textures say it.</param>
internal readonly record struct SurfaceKey(string Material, int Layer, float Roughness = -1f, float Metalness = -1f, float Glow = -1f);

/// <summary>Triangles of one draw call that share a surface.</summary>
/// <param name="Vertices">Indices into the draw call's vertex streams.</param>
/// <param name="Indices">Indices into <paramref name="Vertices"/>, three per triangle.</param>
/// <param name="Sides">For projected surfaces, the axis each vertex is projected along; else null.</param>
internal sealed record MeshPart(SurfaceKey Surface, int[] Vertices, int[] Indices, byte[]? Sides);

/// <summary>The vertex data of a draw call, decoded. Streams the game leaves out are null.</summary>
internal sealed record VertexStreams(Vector3[] Position, Vector3[] Normal, Vector2[] Uv, Vector4[]? Paint, Vector4[]? Blend);

/// <summary>A draw call at a place in the map.</summary>
/// <param name="Tint">Linear.</param>
internal readonly record struct PlacedDraw(int Mesh, int DrawCall, KVObject Data, MapMaterial Material, Matrix4x4 Transform, Vector3 Tint);

/// <summary>
/// A map model's meshes, read once and handed out draw call by draw call. Belongs to one thread; dispose it to let go
/// of the buffers.
/// </summary>
internal sealed class MapModelReader : IDisposable
{
    /// <summary>Painted values are rounded to this many steps, so that a wall is one material and not hundreds.</summary>
    private const float PaintSteps = 8f;

    private readonly List<Resource> resources = [];
    private readonly List<(int Index, VMesh Mesh, List<KVObject> DrawCalls)> meshes = [];
    private readonly Dictionary<string, VertexStreams> streams = [];
    private readonly Dictionary<(int Mesh, int DrawCall, string Material), List<MeshPart>> parts = [];
    private readonly MapMaterialReader materials;
    private readonly MapTextures textures;
    private readonly Model model;

    private MapModelReader(Resource resource, Model model, MapMaterialReader materials, MapTextures textures)
    {
        resources.Add(resource);
        this.model = model;
        this.materials = materials;
        this.textures = textures;
    }

    /// <returns>Null when the model is not in the game files.</returns>
    public static MapModelReader? Open(MapArchive archive, string path, bool aggregate, MapMaterialReader materials, MapTextures textures)
    {
        if (archive.TryLoad(path) is not { } resource)
        {
            return null;
        }

        var reader = new MapModelReader(resource, (Model)resource.DataBlock!, materials, textures);
        try
        {
            reader.ReadMeshes(archive, aggregate);
            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private void ReadMeshes(MapArchive archive, bool aggregate)
    {
        var level = model.LodInfo.LowestLevel;
        var groups = model.MeshGroups;

        // A model that declares no mesh groups shows every mesh; otherwise only the default choice.
        bool Shown(int mesh) => groups.Names.Count <= 1 || (groups.GetMeshMask(mesh) & groups.DefaultMask) != 0;

        // An aggregate keeps every level of detail in one mesh; its fragments say which draw calls to take.
        foreach (var m in aggregate ? model.GetEmbeddedMeshes() : model.GetEmbeddedMeshesForLod(level).Where(m => Shown(m.MeshIndex)))
        {
            meshes.Add((m.MeshIndex, m.Mesh, DrawCallsOf(m.Mesh)));
        }

        foreach (var m in model.GetReferenceMeshNamesForLod(level).Where(m => aggregate || Shown(m.MeshIndex)))
        {
            if (archive.TryLoad(m.MeshName) is { } resource)
            {
                resources.Add(resource);
                var mesh = (VMesh)resource.DataBlock!;
                meshes.Add((m.MeshIndex, mesh, DrawCallsOf(mesh)));
            }
        }
    }

    private static List<KVObject> DrawCallsOf(VMesh mesh) =>
        [.. mesh.Data.GetArray("m_sceneObjects").SelectMany(static o => o.GetArray("m_drawCalls"))];

    /// <summary>What a placement draws, always in the same order. Materials that only the map editor shows are left out.</summary>
    public IEnumerable<PlacedDraw> Draws(MapPlacement placement)
    {
        if (placement.Pieces is { } pieces)
        {
            if (meshes.Count == 0)
            {
                yield break;
            }

            var calls = meshes[0].DrawCalls;
            foreach (var piece in pieces)
            {
                var call = calls[piece.DrawCall];
                if (VMesh.GetMaterialName(call) is { Length: > 0 } name && materials.Get(name) is { } material)
                {
                    yield return new PlacedDraw(0, piece.DrawCall, call, material, piece.Transform, piece.Tint * DrawTint(call));
                }
            }

            yield break;
        }

        var skin = SkinTable(placement.Skin);
        for (var m = 0; m < meshes.Count; m++)
        {
            for (var d = 0; d < meshes[m].DrawCalls.Count; d++)
            {
                var call = meshes[m].DrawCalls[d];
                if (VMesh.GetMaterialName(call) is not { Length: > 0 } own)
                {
                    continue;
                }

                var name = WorldNode.MaterialOverride.Find(placement.MaterialOverrides, meshes[m].Index, d) ?? skin?.GetValueOrDefault(own) ?? own;
                if (materials.Get(name) is { } material)
                {
                    yield return new PlacedDraw(m, d, call, material, placement.Transform, placement.Tint * DrawTint(call));
                }
            }
        }
    }

    private static Vector3 DrawTint(KVObject call) =>
        call.ContainsKey("m_vTintColor") ? call.GetSubCollection("m_vTintColor").ToVector3() : Vector3.One;

    private Dictionary<string, string>? SkinTable(string? skin)
    {
        if (skin is null)
        {
            return null;
        }

        var groups = model.GetMaterialGroups().ToArray();
        var index = Array.FindIndex(groups, g => g.Name == skin);
        if (index <= 0)
        {
            return null;
        }

        var table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in groups[0].Materials.Zip(groups[index].Materials))
        {
            table[from] = to;
        }

        return table;
    }

    public VertexStreams Streams(in PlacedDraw draw)
    {
        var buffers = draw.Data.GetArray("m_vertexBuffers").Select(static b => b.GetInt32Property("m_hBuffer")).ToArray();
        var key = $"{draw.Mesh}:{string.Join(',', buffers)}";
        if (!streams.TryGetValue(key, out var result))
        {
            streams[key] = result = Decode(meshes[draw.Mesh].Mesh.VBIB, buffers);
        }

        return result;
    }

    private static VertexStreams Decode(VBIB vbib, int[] buffers)
    {
        Vector3[]? position = null, normal = null;
        Vector2[]? uv = null;
        Vector4[]? paint = null, blend = null;
        foreach (var buffer in buffers.Select(b => vbib.VertexBuffers[b]))
        {
            foreach (var field in buffer.InputLayoutFields)
            {
                switch (field.SemanticName, field.SemanticIndex)
                {
                    case ("POSITION", 0):
                        position ??= VBIB.GetVector3AttributeArray(buffer, field);
                        break;
                    case ("NORMAL", 0):
                        normal ??= VBIB.GetNormalTangentArray(buffer, field).Normals;
                        break;
                    case ("TEXCOORD", 0) when VBIB.GetFormatInfo(field).ElementCount == 2:
                        uv ??= VBIB.GetVector2AttributeArray(buffer, field);
                        break;
                    case ("COLOR", 0) when VBIB.GetFormatInfo(field).ElementCount == 4:
                        paint ??= VBIB.GetVector4AttributeArray(buffer, field);
                        break;
                    case ("TEXCOORD", 4) when VBIB.GetFormatInfo(field).ElementCount == 4:
                        blend ??= VBIB.GetVector4AttributeArray(buffer, field);
                        break;
                }
            }
        }

        if (position is null)
        {
            throw new InvalidDataException("A mesh has no positions.");
        }

        return new VertexStreams(position, normal ?? [.. Enumerable.Repeat(Vector3.UnitZ, position.Length)], uv ?? new Vector2[position.Length], paint, blend);
    }

    /// <summary>The draw call's triangles, split by the surface that covers most of each.</summary>
    public List<MeshPart> Parts(in PlacedDraw draw)
    {
        // Which side a projected surface faces depends on where the piece stands, so those cannot be shared between places.
        var projected = draw.Material.Layers.Any(static l => l.Uv.PlanarTiling > 0f);
        if (projected)
        {
            return Split(draw);
        }

        var key = (draw.Mesh, draw.DrawCall, draw.Material.Path);
        if (!parts.TryGetValue(key, out var result))
        {
            parts[key] = result = Split(draw);
        }

        return result;
    }

    private List<MeshPart> Split(in PlacedDraw draw)
    {
        var vbib = meshes[draw.Mesh].Mesh.VBIB;
        var indexBuffer = vbib.IndexBuffers[draw.Data.GetSubCollection("m_indexBuffer").GetInt32Property("m_hBuffer")];
        var indices = GltfModelExporter.ReadIndices(indexBuffer, draw.Data.GetInt32Property("m_nStartIndex"), draw.Data.GetInt32Property("m_nIndexCount"), draw.Data.GetInt32Property("m_nBaseVertex"));
        var vertices = Streams(draw);
        var material = draw.Material;
        var toWorld = draw.Transform;

        if (indices.Length < 3)
        {
            return [];
        }

        var thresholds = material.Layers.Count > 1 && vertices.Blend is not null ? material.Reveals.Select(Threshold).ToArray() : null;

        var low = indices.Min();
        var span = indices.Max() - low + 1;
        var builders = new Dictionary<SurfaceKey, PartBuilder>();
        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            var (a, b, c) = (indices[i], indices[i + 1], indices[i + 2]);
            var layer = 0;
            if (thresholds is not null)
            {
                var blend = (vertices.Blend![a] + vertices.Blend[b] + vertices.Blend[c]) / 3f;
                if (blend.X >= thresholds[0])
                {
                    layer = 1;
                }

                if (thresholds.Length > 1 && blend.Y >= thresholds[1])
                {
                    layer = 2;
                }
            }

            var key = new SurfaceKey(material.Path, layer);
            if (material.SurfaceIsPainted)
            {
                var paint = vertices.Blend is { } p ? (p[a] + p[b] + p[c]) / 3f : new Vector4(1f, 0f, 0f, 1f);
                key = key with { Roughness = Step(paint.X), Metalness = Step(paint.Y), Glow = Step(paint.Z) };
            }

            var side = 0;
            if (material.Layers[layer].Uv.PlanarTiling > 0f)
            {
                var pa = Vector3.Transform(vertices.Position[a], toWorld);
                var face = Vector3.Abs(Vector3.Cross(Vector3.Transform(vertices.Position[b], toWorld) - pa, Vector3.Transform(vertices.Position[c], toWorld) - pa));
                side = face.X > face.Y && face.X > face.Z ? 1 : face.Y > face.Z ? 2 : 3;
            }

            if (!builders.TryGetValue(key, out var builder))
            {
                builders[key] = builder = new PartBuilder(low, span);
            }

            builder.Add(a, side);
            builder.Add(b, side);
            builder.Add(c, side);
        }

        return [.. builders.Select(static b => b.Value.Build(b.Key))];
    }

    private static float Step(float value) => MathF.Round(value * PaintSteps) / PaintSteps;

    /// <summary>The painted value from which a layer covers more than half of the surface: the shader's reveal at the mask's average.</summary>
    private float Threshold(LayerReveal reveal)
    {
        var mask = textures.AverageRed(reveal.Mask);
        mask = reveal.Invert ? 1f - mask : mask;
        var half = reveal.Offset * 0.5f;
        var middle = 0.5f + half;
        var remapped = mask < 0.5f ? Math.Clamp(mask * 2f, 0f, 1f) * middle : Math.Clamp((mask - 0.5f) * 2f, 0f, 1f) * (0.5f - half) + middle;
        return Math.Clamp(remapped, 1e-4f, 0.9999f) * (1f - 2f * reveal.Softness) + reveal.Softness;
    }

    public void Dispose()
    {
        foreach (var resource in resources)
        {
            resource.Dispose();
        }

        resources.Clear();
    }

    /// <summary>Collects triangles and numbers the vertices they use from zero.</summary>
    private sealed class PartBuilder(int low, int span)
    {
        private readonly int[]?[] numbers = new int[]?[4];
        private readonly List<int> vertices = [];
        private readonly List<int> indices = [];
        private readonly List<byte> sides = [];

        /// <param name="side">0 for a surface with its own UVs, else the axis (1 to 3) it is projected along.</param>
        public void Add(int vertex, int side)
        {
            var known = numbers[side] ??= new int[span];
            ref var number = ref known[vertex - low];
            if (number == 0)
            {
                vertices.Add(vertex);
                sides.Add((byte)side);
                number = vertices.Count;
            }

            indices.Add(number - 1);
        }

        public MeshPart Build(SurfaceKey key) => new(key, [.. vertices], [.. indices], sides.Any(static s => s != 0) ? [.. sides] : null);
    }
}
