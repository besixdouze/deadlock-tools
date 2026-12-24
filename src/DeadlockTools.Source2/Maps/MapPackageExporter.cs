using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using DeadlockTools.Core;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Maps;
using DeadlockTools.Core.Weapons;
using DeadlockTools.Source2.Export;
using DeadlockTools.Source2.Vpk;
using Microsoft.Win32.SafeHandles;

namespace DeadlockTools.Source2.Maps;

/// <summary>
/// Writes a map as a package: one glTF whose objects are squares of a grid, with one mesh part per material in each.
/// The game places tens of thousands of pieces; as objects of their own no 3D program would open them, so they are
/// joined. The geometry goes to disk in two passes (count, then write at known places), which keeps the memory low
/// although the main map is more than a gigabyte.
/// </summary>
public sealed class MapPackageExporter(GameSession session, MapCatalog maps, OverridesFile? overrides = null)
{
    /// <summary>A .bin file is closed after this many bytes; some programs cannot read one past two gigabytes.</summary>
    private const long BufferLimit = 900_000_000;

    /// <summary>How far decals stand off the surface they lie on, in metres, so the two do not flicker.</summary>
    private const float DecalOffset = 0.01f;

    private const float InchesToMetres = 0.0254f;

    /// <summary>Read by the Blender add-on (map_import.py).</summary>
    private const string TintMaskExtra = "tint_mask_average";

    /// <summary>The game is Z up and glTF is Y up: the same turn ValveResourceFormat gives every model it exports.</summary>
    private static readonly Matrix4x4 ToGltf = Matrix4x4.CreateScale(InchesToMetres) * Matrix4x4.CreateFromQuaternion(new Quaternion(-0.5f, -0.5f, -0.5f, 0.5f));

    private static int Threads => Math.Max(1, Environment.ProcessorCount - 2);

    public ExportResult Export(ExportRequest request, IProgress<JobProgress> progress, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var map = maps.Find(request.HeroId);
        var packageName = MapCatalog.PackageFolderName(map, request.Squares, session.Install.Build);
        Directory.CreateDirectory(request.OutputFolder);
        var finalFolder = Path.Combine(request.OutputFolder, packageName);
        if (Directory.Exists(finalFolder) && !request.Overwrite)
        {
            throw new IOException($"{finalFolder} already exists. Pass --overwrite to replace it.");
        }

        var workFolder = Path.Combine(request.OutputFolder, $".{packageName}.partial-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(Path.Combine(workFolder, MapPictureFiles.FolderName));
        try
        {
            var manifest = Write(map, request, workFolder, stopwatch, progress, ct);
            progress.Report(new JobProgress("Finishing"));
            var leftover = PackageFolders.Replace(workFolder, finalFolder);
            var files = Directory.GetFiles(finalFolder, "*", SearchOption.AllDirectories);
            return new ExportResult(finalFolder, Path.Combine(finalFolder, PackageManifest.FileName), stopwatch.Elapsed,
                files.Sum(static f => new FileInfo(f).Length), files.Length, leftover is null ? manifest.Warnings : [.. manifest.Warnings, leftover]);
        }
        catch
        {
            FolderTree.TryDelete(workFolder);
            throw;
        }
    }

    /// <summary>The size is known before the first large file is written, so a full disk is reported at once.</summary>
    private static void RequireSpace(string folder, long bytes)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(folder));
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return; // a network folder: its free space cannot be asked this way
        }

        var free = new DriveInfo(root).AvailableFreeSpace;
        if (free < bytes)
        {
            throw new IOException(string.Create(CultureInfo.InvariantCulture, $"The map's geometry takes {bytes / 1e9:0.0} GB, and {root} has {free / 1e9:0.0} GB free."));
        }
    }

    private PackageManifest Write(MapSummary map, ExportRequest request, string folder, Stopwatch stopwatch, IProgress<JobProgress> progress, CancellationToken ct)
    {
        var warnings = new List<string>();
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Threads, CancellationToken = ct };

        progress.Report(new JobProgress("Reading map"));
        using var archive = MapArchive.Open(map);
        var models = MapReader.Read(archive, warnings, ct);
        var materials = new MapMaterialReader(archive);
        var textures = new MapTextures(archive, new MapPictureFiles(folder), request.TextureSize);

        // First pass: which surfaces are where, and how large each joined part gets.
        var counted = new List<PartPlace>[models.Count];
        var missing = new ConcurrentBag<string>();
        Each(models, parallel, "Measuring", progress, i => counted[i] = Count(archive, models[i], materials, textures, request.Squares, missing));

        var parts = Join(counted, out var tinted);
        if (parts.Count == 0)
        {
            throw new AssetFailureException(FailureKind.ExportConversion, map.Id, request.Squares is null ? $"{map.Name} has nothing to draw." : $"{map.Name} has nothing in these squares.");
        }

        // The pictures, before the geometry: how much of a surface takes the tint is known only from its mask.
        var surfaces = parts.Values.Select(static p => p.Surface).Distinct().OrderBy(static s => s.Material, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static s => s.Layer).ThenBy(static s => s.Roughness).ThenBy(static s => s.Metalness).ThenBy(static s => s.Glow).ToList();
        var baked = new BakedMaterial[surfaces.Count];
        var pictureThreads = request.TextureSize is > 0 and <= 1024 ? parallel : new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Threads), CancellationToken = ct };
        Each(surfaces, pictureThreads, "Materials", progress, i => baked[i] = Bake(surfaces[i], materials.Get(surfaces[i].Material)!, textures));
        var bakedBySurface = surfaces.Select(static (s, i) => (s, i)).ToDictionary(static x => x.s, x => baked[x.i]);

        // Second pass: every vertex to its place in the files.
        var buffers = LayOut(map, parts, tinted);
        RequireSpace(folder, buffers.Sum(static b => b.Length));
        var handles = buffers.Select(b => File.OpenHandle(Path.Combine(folder, b.Name), FileMode.CreateNew, FileAccess.Write, FileShare.None, FileOptions.None, b.Length)).ToList();
        try
        {
            Each(models, parallel, "Geometry", progress, i => WriteModel(archive, models[i], counted[i], materials, textures, parts, bakedBySurface, handles));
        }
        finally
        {
            handles.ForEach(static h => h.Dispose());
        }

        progress.Report(new JobProgress("Writing glTF"));
        warnings.AddRange(missing.Order(StringComparer.OrdinalIgnoreCase).Select(static m => $"The map uses {m}, which is not in the game files; it is left out."));
        warnings.AddRange(materials.Problems);
        warnings.AddRange(textures.Problems);

        var names = NameMaterials(surfaces);
        var gltf = BuildGltf(map, parts, surfaces, baked, names, buffers, out var meshes);
        File.WriteAllText(Path.Combine(folder, map.Id + ".gltf"), gltf.ToJsonString());

        var manifest = new PackageManifest
        {
            AppVersion = Branding.AppVersion,
            GameBuild = session.Install.Build,
            TestedBuild = overrides?.LastTestedBuild,
            Parser = ParserInfo.Description,
            Kind = AssetKind.Map,
            Hero = new ManifestHero(map.Id, MapCatalog.PackageName(map, request.Squares), MapArchive.WorldFile(map.Id)),
            Gltf = map.Id + ".gltf",
            Weapon = new ManifestWeapon([], [], [], WeaponConfidence.NotFound, "Maps have no weapon.", []),
            Meshes = meshes,
            Materials = [.. surfaces.Select((s, i) => new ManifestMaterial(names[i], s.Material, materials.Get(s.Material)!.Shader, []))],
            Warnings = [.. warnings.Distinct()],
        };

        File.WriteAllText(Path.Combine(folder, PackageManifest.FileName), manifest.ToJson());
        File.WriteAllText(Path.Combine(folder, "report.md"), Report(manifest, parts, textures.Written, request, stopwatch.Elapsed));
        return manifest;
    }

    /// <summary>Runs one step over many things on several threads and counts them for the user.</summary>
    internal static void Each<T>(IReadOnlyList<T> items, ParallelOptions options, string step, IProgress<JobProgress> progress, Action<int> run)
    {
        var done = 0;
        var counter = new Lock();
        try
        {
            Parallel.For(0, items.Count, options, i =>
            {
                run(i);
                lock (counter)
                {
                    progress.Report(new JobProgress(step, ++done, items.Count));
                }
            });
        }
        catch (AggregateException e) when (e.InnerExceptions.Count > 0)
        {
            // The first failure explains it; the others are usually the same one on other threads.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
        }
    }

    private readonly record struct PartKey(int X, int Y, MapLayerKind Kind, SurfaceKey Surface);

    /// <summary>One part of one placed draw call, and where in its joined part it goes. Without vertices it is not exported.</summary>
    private readonly record struct PartPlace(PartKey Key, int Vertices, int Indices, bool Tinted, int FirstVertex = 0, int FirstIndex = 0);

    /// <summary>All triangles of one surface in one square: a primitive of the glTF.</summary>
    private sealed class JoinedPart(PartKey key)
    {
        private readonly Lock bounds = new();

        public PartKey Key => key;
        public SurfaceKey Surface => key.Surface;
        public int Vertices { get; set; }
        public int Indices { get; set; }
        public int Buffer { get; set; }
        public long Positions { get; set; }
        public long Normals { get; set; }
        public long Uvs { get; set; }

        /// <summary>-1 when nothing on this surface is tinted.</summary>
        public long Colors { get; set; } = -1;
        public long IndexStart { get; set; }
        public Vector3 Low { get; private set; } = new(float.MaxValue);
        public Vector3 High { get; private set; } = new(float.MinValue);

        public void Cover(Vector3 low, Vector3 high)
        {
            lock (bounds)
            {
                Low = Vector3.Min(Low, low);
                High = Vector3.Max(High, high);
            }
        }
    }

    private sealed record BufferFile(string Name)
    {
        public long Length { get; set; }
    }

    /// <summary>A surface as glTF describes it, its pictures written.</summary>
    private sealed record BakedMaterial(MapMaterial Material, MapSurface Surface, BakedColor Color, string? Normal, BakedSurface Rough, BakedGlow? Glow)
    {
        /// <summary>How much of a vertex tint the surface takes: exact per texel is not possible in glTF, so the mask's average stands in.</summary>
        public float TintAmount => TintAmountOf(Surface, Color);
    }

    internal static float TintAmountOf(MapSurface surface, BakedColor color) => surface.TintStrength * (surface.VertexTintIsMasked ? color.MaskAverage : 1f);

    private static List<PartPlace> Count(MapArchive archive, MapModel model, MapMaterialReader materials, MapTextures textures, IReadOnlySet<MapSquare>? squares, ConcurrentBag<string> missing)
    {
        var places = new List<PartPlace>();
        using var reader = MapModelReader.Open(archive, model.Path, model.Placements[0].Pieces is not null, materials, textures);
        if (reader is null)
        {
            missing.Add(model.Path);
            return places;
        }

        foreach (var placement in model.Placements)
        {
            foreach (var draw in reader.Draws(placement))
            {
                var vertices = reader.Streams(draw);
                foreach (var part in reader.Parts(draw))
                {
                    var kind = placement.Breakable ? MapLayerKind.Breakables : draw.Material.IsBackdrop ? MapLayerKind.Backdrop : draw.Material.IsDecal ? MapLayerKind.Decals : MapLayerKind.Scenery;
                    var (low, high) = Bounds(part, vertices, draw.Transform);
                    if (squares is not null && (kind == MapLayerKind.Backdrop || !MapRules.Reaches(low.X, low.Y, high.X, high.Y, squares)))
                    {
                        places.Add(default);
                        continue;
                    }

                    // Whole models stay in one square; the pieces of an aggregate go where they stand.
                    var center = placement.Pieces is null ? placement.Transform.Translation : (low + high) / 2f;
                    var (x, y) = MapRules.SquareOf(center.X, center.Y);
                    places.Add(new PartPlace(new PartKey(x, y, kind, part.Surface), part.Vertices.Length, part.Indices.Length, IsTinted(draw, part, vertices)));
                }
            }
        }

        return places;
    }

    private static (Vector3 Low, Vector3 High) Bounds(MeshPart part, VertexStreams vertices, Matrix4x4 transform)
    {
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        foreach (var v in part.Vertices)
        {
            var position = Vector3.Transform(vertices.Position[v], transform);
            low = Vector3.Min(low, position);
            high = Vector3.Max(high, position);
        }

        return (low, high);
    }

    private static bool IsTinted(in PlacedDraw draw, MeshPart part, VertexStreams vertices)
    {
        if (draw.Tint != Vector3.One)
        {
            return true;
        }

        if (vertices.Paint is not { } paint)
        {
            return false;
        }

        var kind = draw.Material.Paint;
        return kind != VertexPaint.None && part.Vertices.Any(v => paint[v].AsVector3() != Vector3.One && (kind == VertexPaint.Multiplied || paint[v].W > 0f));
    }

    /// <summary>Gives every placed part its place in the joined part, in the order of the models, so a run always writes the same file.</summary>
    private static Dictionary<PartKey, JoinedPart> Join(List<PartPlace>[] counted, out HashSet<SurfaceKey> tinted)
    {
        var parts = new Dictionary<PartKey, JoinedPart>();
        tinted = [];
        foreach (var list in counted)
        {
            var places = CollectionsMarshal.AsSpan(list);
            foreach (ref var place in places)
            {
                if (place.Vertices == 0)
                {
                    continue;
                }

                if (!parts.TryGetValue(place.Key, out var part))
                {
                    parts[place.Key] = part = new JoinedPart(place.Key);
                }

                place = place with { FirstVertex = part.Vertices, FirstIndex = part.Indices };
                part.Vertices += place.Vertices;
                part.Indices += place.Indices;
                if (place.Tinted)
                {
                    tinted.Add(place.Key.Surface);
                }
            }
        }

        return parts;
    }

    private static IEnumerable<JoinedPart> InOrder(Dictionary<PartKey, JoinedPart> parts) => parts.Values
        .OrderBy(static p => p.Key.Kind).ThenBy(static p => p.Key.Y).ThenBy(static p => p.Key.X)
        .ThenBy(static p => p.Surface.Material, StringComparer.OrdinalIgnoreCase).ThenBy(static p => p.Surface.Layer)
        .ThenBy(static p => p.Surface.Roughness).ThenBy(static p => p.Surface.Metalness).ThenBy(static p => p.Surface.Glow);

    private static List<BufferFile> LayOut(MapSummary map, Dictionary<PartKey, JoinedPart> parts, HashSet<SurfaceKey> tinted)
    {
        var buffers = new List<BufferFile> { new(map.Id + ".bin") };
        foreach (var part in InOrder(parts))
        {
            if (buffers[^1].Length > BufferLimit)
            {
                buffers.Add(new BufferFile($"{map.Id}_{buffers.Count + 1}.bin"));
            }

            var buffer = buffers[^1];
            part.Buffer = buffers.Count - 1;
            long Take(long bytes)
            {
                var start = buffer.Length;
                buffer.Length += bytes;
                return start;
            }

            part.Positions = Take(part.Vertices * 12L);
            part.Normals = Take(part.Vertices * 12L);
            part.Uvs = Take(part.Vertices * 8L);
            part.Colors = tinted.Contains(part.Surface) ? Take(part.Vertices * 8L) : -1;
            part.IndexStart = Take(part.Indices * 4L);
        }

        return buffers;
    }

    private static BakedMaterial Bake(SurfaceKey key, MapMaterial material, MapTextures textures)
    {
        var surface = material.Layers[key.Layer];
        if (surface.Window is { } window)
        {
            var (front, light) = textures.Window(window);
            return new BakedMaterial(material, surface, front, textures.Normal(surface.Normal), textures.Surface(surface.Surface), light);
        }

        var color = textures.Color(surface.Color);
        if (!material.SurfaceIsPainted)
        {
            return new BakedMaterial(material, surface, color, textures.Normal(surface.Normal), textures.Surface(surface.Surface),
                surface.Glow is { } glow ? textures.Glow(glow, surface.Color) : null);
        }

        // Painted surfaces glow in their own colour, as strongly as the paint says.
        var painted = key.Glow > 0f ? new BakedGlow(color.File, color.File is null ? color.Plain.AsVector3() : Vector3.One, key.Glow) : null;
        return new BakedMaterial(material, surface, color, null, new BakedSurface(null, key.Roughness, key.Metalness), painted);
    }

    private static void WriteModel(MapArchive archive, MapModel model, List<PartPlace> places, MapMaterialReader materials, MapTextures textures,
        Dictionary<PartKey, JoinedPart> parts, Dictionary<SurfaceKey, BakedMaterial> baked, List<SafeFileHandle> files)
    {
        if (places.All(static p => p.Vertices == 0))
        {
            return;
        }

        using var reader = MapModelReader.Open(archive, model.Path, model.Placements[0].Pieces is not null, materials, textures)!;
        var next = 0;
        foreach (var placement in model.Placements)
        {
            foreach (var draw in reader.Draws(placement))
            {
                var vertices = reader.Streams(draw);
                foreach (var part in reader.Parts(draw))
                {
                    var place = places[next++];
                    if (place.Vertices > 0)
                    {
                        WritePart(draw, vertices, part, place, parts[place.Key], baked[place.Key.Surface], files);
                    }
                }
            }
        }
    }

    private static void WritePart(in PlacedDraw draw, VertexStreams vertices, MeshPart part, PartPlace place, JoinedPart joined, BakedMaterial baked, List<SafeFileHandle> files)
    {
        var count = part.Vertices.Length;
        var positions = new Vector3[count];
        var normals = new Vector3[count];
        var uvs = new Vector2[count];

        var placeInGltf = draw.Transform * ToGltf;
        // Normals of a stretched object do not stretch with it.
        var turn = Matrix4x4.Invert(placeInGltf, out var inverse) ? Matrix4x4.Transpose(inverse) : placeInGltf;
        var stretch = StretchOf(draw.Transform);

        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        for (var i = 0; i < count; i++)
        {
            var v = part.Vertices[i];
            var normal = Vector3.TransformNormal(vertices.Normal[v], turn);
            var length = normal.Length();
            normals[i] = length > 1e-12f && float.IsFinite(length) ? normal / length : Vector3.UnitY;

            positions[i] = Vector3.Transform(vertices.Position[v], placeInGltf);
            if (baked.Material.IsDecal)
            {
                positions[i] += normals[i] * DecalOffset;
            }

            low = Vector3.Min(low, positions[i]);
            high = Vector3.Max(high, positions[i]);
            uvs[i] = part.Sides is { } sides && sides[i] != 0
                ? PlanarUv(Vector3.Transform(vertices.Position[v], draw.Transform), sides[i], baked.Surface.Uv)
                : MeshUv(vertices.Uv[v], stretch, baked.Surface.Uv);
        }

        joined.Cover(low, high);
        var file = files[joined.Buffer];
        RandomAccess.Write(file, MemoryMarshal.AsBytes(positions.AsSpan()), joined.Positions + place.FirstVertex * 12L);
        RandomAccess.Write(file, MemoryMarshal.AsBytes(normals.AsSpan()), joined.Normals + place.FirstVertex * 12L);
        RandomAccess.Write(file, MemoryMarshal.AsBytes(uvs.AsSpan()), joined.Uvs + place.FirstVertex * 8L);
        if (joined.Colors >= 0)
        {
            RandomAccess.Write(file, MemoryMarshal.AsBytes(Colors(draw, vertices, part, baked.TintAmount).AsSpan()), joined.Colors + place.FirstVertex * 8L);
        }

        // A mirrored piece turns its triangles inside out; swapping two corners turns them back.
        var mirrored = draw.Transform.GetDeterminant() < 0f;
        var indices = new int[part.Indices.Length];
        for (var i = 0; i < indices.Length; i += 3)
        {
            indices[i] = part.Indices[i] + place.FirstVertex;
            indices[i + 1] = part.Indices[mirrored ? i + 2 : i + 1] + place.FirstVertex;
            indices[i + 2] = part.Indices[mirrored ? i + 1 : i + 2] + place.FirstVertex;
        }

        RandomAccess.Write(file, MemoryMarshal.AsBytes(indices.AsSpan()), joined.IndexStart + place.FirstIndex * 4L);
    }

    /// <summary>How much a transform stretches along each of the thing's own axes.</summary>
    internal static Vector3 StretchOf(in Matrix4x4 transform) => new(
        new Vector3(transform.M11, transform.M12, transform.M13).Length(),
        new Vector3(transform.M21, transform.M22, transform.M23).Length(),
        new Vector3(transform.M31, transform.M32, transform.M33).Length());

    internal static Vector2 MeshUv(Vector2 uv, Vector3 stretch, UvRecipe recipe)
    {
        static float Stretch(float value, int axis, float origin, Vector3 by) => axis is < 1 or > 3 || value < 0f ? value : (value - origin) * by[axis - 1] + origin;
        uv = new Vector2(Stretch(uv.X, recipe.StretchAxisU, recipe.StretchOriginU, stretch), Stretch(uv.Y, recipe.StretchAxisV, recipe.StretchOriginV, stretch));
        return Transform(uv, recipe.Transform);
    }

    private static Vector2 Transform(Vector2 uv, Vector4 transform)
    {
        if (transform == Vector4.UnitX)
        {
            return uv;
        }

        var scale = transform.X;
        uv += new Vector2(transform.Z, transform.W) / (scale == 0f ? 1f : scale);
        var (sin, cos) = MathF.SinCos(transform.Y * MathF.PI / 180f);
        return scale * new Vector2(cos * uv.X - sin * uv.Y, sin * uv.X + cos * uv.Y);
    }

    internal static Vector2 PlanarUv(Vector3 position, int side, UvRecipe recipe) => (side switch
    {
        1 => new Vector2(position.Y, -position.Z),
        2 => new Vector2(position.X, -position.Z),
        _ => new Vector2(position.X, -position.Y),
    }) / recipe.PlanarTiling;

    /// <summary>The tint of the thing times its paint, as far as the surface takes it: linear, 16 bits per channel.</summary>
    internal static ulong[] Colors(in PlacedDraw draw, VertexStreams vertices, MeshPart part, float amount)
    {
        var result = new ulong[part.Vertices.Length];
        for (var i = 0; i < result.Length; i++)
        {
            var v = part.Vertices[i];
            var color = draw.Tint;
            if (draw.Material.SurfaceIsPainted && vertices.Blend is { } blend)
            {
                color = Vector3.Lerp(Vector3.One, color, blend[v].W);
            }

            if (vertices.Paint is { } paint && draw.Material.Paint != VertexPaint.None)
            {
                var painted = ValveResourceFormat.Utils.ColorSpace.SrgbGammaToLinear(paint[v].AsVector3());
                color *= draw.Material.Paint == VertexPaint.WeighedByAlpha ? Vector3.Lerp(Vector3.One, painted, paint[v].W) : painted;
            }

            color = Vector3.Clamp(Vector3.Lerp(Vector3.One, color, amount), Vector3.Zero, Vector3.One) * 65535f;
            result[i] = (ulong)(ushort)color.X | (ulong)(ushort)color.Y << 16 | (ulong)(ushort)color.Z << 32 | 0xFFFFUL << 48;
        }

        return result;
    }

    private static List<string> NameMaterials(List<SurfaceKey> surfaces)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>(surfaces.Count);
        foreach (var surface in surfaces)
        {
            var name = Path.GetFileNameWithoutExtension(surface.Material);
            if (surface.Layer > 0)
            {
                name += $" layer {surface.Layer + 1}";
            }

            var unique = name;
            for (var i = 2; !taken.Add(unique); i++)
            {
                unique = $"{name} ({i})";
            }

            names.Add(unique);
        }

        return names;
    }

    private static JsonObject BuildGltf(MapSummary map, Dictionary<PartKey, JoinedPart> parts, List<SurfaceKey> surfaces, BakedMaterial[] baked, List<string> names,
        List<BufferFile> buffers, out List<ManifestMesh> manifestMeshes)
    {
        var images = new Dictionary<string, int>(StringComparer.Ordinal);
        int Texture(string file)
        {
            if (!images.TryGetValue(file, out var index))
            {
                images[file] = index = images.Count;
            }

            return index;
        }

        var strongGlow = false;
        var materials = new JsonArray();
        for (var i = 0; i < surfaces.Count; i++)
        {
            materials.Add(DescribeMaterial(names[i], baked[i], Texture, ref strongGlow));
        }

        var views = new JsonArray();
        var accessors = new JsonArray();
        int Accessor(JoinedPart part, long offset, long bytes, int count, int componentType, string type, bool isIndex = false, bool normalized = false, bool withBounds = false)
        {
            views.Add(new JsonObject { ["buffer"] = part.Buffer, ["byteOffset"] = offset, ["byteLength"] = bytes, ["target"] = isIndex ? 34963 : 34962 });
            var accessor = new JsonObject { ["bufferView"] = views.Count - 1, ["componentType"] = componentType, ["count"] = count, ["type"] = type };
            if (normalized)
            {
                accessor["normalized"] = true;
            }

            if (withBounds)
            {
                accessor["min"] = new JsonArray(part.Low.X, part.Low.Y, part.Low.Z);
                accessor["max"] = new JsonArray(part.High.X, part.High.Y, part.High.Z);
            }

            accessors.Add(accessor);
            return accessors.Count - 1;
        }

        var materialIndex = surfaces.Select(static (s, i) => (s, i)).ToDictionary(static x => x.s, static x => x.i);
        var meshes = new JsonArray();
        var nodes = new JsonArray();
        manifestMeshes = [];
        foreach (var square in InOrder(parts).GroupBy(static p => (p.Key.Kind, p.Key.X, p.Key.Y)))
        {
            var name = $"{map.Id} {square.Key.Kind.ToString().ToLowerInvariant()} {square.Key.X} {square.Key.Y}";
            var primitives = new JsonArray();
            foreach (var part in square)
            {
                var attributes = new JsonObject
                {
                    ["POSITION"] = Accessor(part, part.Positions, part.Vertices * 12L, part.Vertices, 5126, "VEC3", withBounds: true),
                    ["NORMAL"] = Accessor(part, part.Normals, part.Vertices * 12L, part.Vertices, 5126, "VEC3"),
                    ["TEXCOORD_0"] = Accessor(part, part.Uvs, part.Vertices * 8L, part.Vertices, 5126, "VEC2"),
                };
                if (part.Colors >= 0)
                {
                    attributes["COLOR_0"] = Accessor(part, part.Colors, part.Vertices * 8L, part.Vertices, 5123, "VEC4", normalized: true);
                }

                primitives.Add(new JsonObject
                {
                    ["attributes"] = attributes,
                    ["indices"] = Accessor(part, part.IndexStart, part.Indices * 4L, part.Indices, 5125, "SCALAR", isIndex: true),
                    ["material"] = materialIndex[part.Surface],
                });
            }

            meshes.Add(new JsonObject { ["name"] = name, ["primitives"] = primitives });
            nodes.Add(new JsonObject { ["name"] = name, ["mesh"] = meshes.Count - 1 });
            manifestMeshes.Add(new ManifestMesh(name, square.Key.Kind.ToString().ToLowerInvariant(), true, false));
        }

        var gltf = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = $"{Branding.ProductName} {Branding.AppVersion}" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["name"] = map.Name, ["nodes"] = new JsonArray([.. Enumerable.Range(0, nodes.Count).Select(static i => (JsonNode)i)]) }),
            ["nodes"] = nodes,
            ["meshes"] = meshes,
            ["materials"] = materials,
            ["accessors"] = accessors,
            ["bufferViews"] = views,
            ["buffers"] = new JsonArray([.. buffers.Select(static b => (JsonNode)new JsonObject { ["uri"] = Uri.EscapeDataString(b.Name), ["byteLength"] = b.Length })]),
        };
        if (images.Count > 0)
        {
            gltf["samplers"] = new JsonArray(new JsonObject { ["magFilter"] = 9729, ["minFilter"] = 9987, ["wrapS"] = 10497, ["wrapT"] = 10497 });
            gltf["textures"] = new JsonArray([.. Enumerable.Range(0, images.Count).Select(static i => (JsonNode)new JsonObject { ["sampler"] = 0, ["source"] = i })]);
            gltf["images"] = new JsonArray([.. images.OrderBy(static i => i.Value).Select(static i => (JsonNode)new JsonObject
            {
                ["uri"] = string.Join('/', i.Key.Split('/').Select(Uri.EscapeDataString)),
                ["mimeType"] = "image/png",
            })]);
        }

        var extensions = new List<string>();
        if (strongGlow)
        {
            extensions.Add("KHR_materials_emissive_strength");
        }

        if (baked.Any(static b => b.Material.Unlit))
        {
            extensions.Add("KHR_materials_unlit");
        }

        if (extensions.Count > 0)
        {
            gltf["extensionsUsed"] = new JsonArray([.. extensions.Select(static e => (JsonNode)e)]);
        }

        return gltf;
    }

    private static JsonObject DescribeMaterial(string name, BakedMaterial baked, Func<string, int> texture, ref bool strongGlow)
    {
        static JsonObject Use(int index) => new() { ["index"] = index };

        var pbr = new JsonObject { ["metallicFactor"] = baked.Rough.Metalness, ["roughnessFactor"] = baked.Rough.Roughness };
        if (baked.Color.File is { } color)
        {
            pbr["baseColorTexture"] = Use(texture(color));
            if (baked.Material.Opacity < 1f)
            {
                pbr["baseColorFactor"] = new JsonArray(1f, 1f, 1f, baked.Material.Opacity);
            }
        }
        else
        {
            pbr["baseColorFactor"] = new JsonArray(baked.Color.Plain.X, baked.Color.Plain.Y, baked.Color.Plain.Z, baked.Material.Alpha == SurfaceAlpha.Opaque ? 1f : baked.Color.Plain.W * baked.Material.Opacity);
        }

        if (baked.Rough.File is { } surface)
        {
            pbr["metallicRoughnessTexture"] = Use(texture(surface));
        }

        var material = new JsonObject { ["name"] = name, ["pbrMetallicRoughness"] = pbr };
        if (baked.Normal is { } normal)
        {
            material["normalTexture"] = Use(texture(normal));
        }

        var extensions = new JsonObject();
        if (baked.Glow is { } glow)
        {
            material["emissiveFactor"] = new JsonArray(Math.Min(glow.Tint.X, 1f), Math.Min(glow.Tint.Y, 1f), Math.Min(glow.Tint.Z, 1f));
            if (glow.File is { } picture)
            {
                material["emissiveTexture"] = Use(texture(picture));
            }

            if (MathF.Abs(glow.Strength - 1f) > 0.001f)
            {
                extensions["KHR_materials_emissive_strength"] = new JsonObject { ["emissiveStrength"] = glow.Strength };
                strongGlow = true;
            }
        }

        if (baked.Material.Unlit)
        {
            extensions["KHR_materials_unlit"] = new JsonObject();
        }

        if (extensions.Count > 0)
        {
            material["extensions"] = extensions;
        }

        if (baked.Material.Alpha != SurfaceAlpha.Opaque)
        {
            material["alphaMode"] = baked.Material.Alpha == SurfaceAlpha.Mask ? "MASK" : "BLEND";
            if (baked.Material.Alpha == SurfaceAlpha.Mask)
            {
                material["alphaCutoff"] = baked.Material.AlphaCutoff;
            }
        }

        if (baked.Material.DoubleSided)
        {
            material["doubleSided"] = true;
        }

        if (baked.Color.MaskInAlpha && baked.Surface.TintStrength > 0f && baked.Surface.VertexTintIsMasked)
        {
            // For the add-on: the colour's alpha says where the vertex tint goes, and this is what it was toned down by.
            material["extras"] = new JsonObject { [TintMaskExtra] = baked.Color.MaskAverage };
        }

        return material;
    }

    private static string Report(PackageManifest manifest, Dictionary<PartKey, JoinedPart> parts, int pictures, ExportRequest request, TimeSpan elapsed)
    {
        var text = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        text.AppendLine(inv, $"# {manifest.Hero.Name} (map), game build {manifest.GameBuild}");
        text.AppendLine();
        text.AppendLine(inv, $"Exported by {Branding.ProductName} {manifest.AppVersion} ({Branding.Disclaimer}) with {manifest.Parser}.");
        if (manifest.TestedBuild is { } tested)
        {
            text.AppendLine(inv, $"{Compatibility.Describe(manifest.GameBuild, tested)}");
        }

        text.AppendLine(inv, $"Export took {elapsed.TotalSeconds:0.0} s.");
        text.AppendLine();
        text.AppendLine("## Contents");
        text.AppendLine();
        text.AppendLine(inv, $"- {parts.Values.Sum(static p => (long)p.Indices) / 3:N0} triangles at the game's highest detail, in {manifest.Meshes.Count} objects.");
        text.AppendLine(inv, $"- The map is cut into squares of {MapRules.SquareSize * InchesToMetres:0} metres. The numbers in an object's name are its square.");
        if (request.Squares is { } squares)
        {
            text.AppendLine(inv, $"- Only {(squares.Count == 1 ? "1 square was" : $"{squares.Count} squares were")} exported. What reaches into them from outside is there whole; the backdrop is not.");
        }

        text.AppendLine("- Decals, breakable boxes and the backdrop (skyline and clouds) are objects of their own, so you can hide them.");
        text.AppendLine(inv, $"- {manifest.Materials.Count} materials and {pictures} pictures, {(request.TextureSize > 0 ? $"at most {request.TextureSize} pixels wide or high" : "at the game's own size")}.");
        text.AppendLine();
        text.AppendLine("## What is different from the game");
        text.AppendLine();
        text.AppendLine("- Lighting is not included: no lamps, sky, fog or baked light. Light the map in your own program.");
        text.AppendLine("- Where the game fades between two or three surfaces, each triangle shows the one that covers most of it.");
        text.AppendLine("- Large stains the game lays over surfaces, and the dark edges between two surfaces, are left out.");
        text.AppendLine("- Windows show the room behind them as one flat picture. Glass is see-through but does not bend what is behind it.");
        text.AppendLine("- Tints that the game masks per pixel are exact in Blender with the add-on; other programs get the mask's average.");
        text.AppendLine("- Smoke, glows, the veils in front of the bases, creatures and troopers are not included.");
        if (manifest.Warnings.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("## Warnings");
            text.AppendLine();
            foreach (var warning in manifest.Warnings)
            {
                text.AppendLine(inv, $"- {warning}");
            }
        }

        return text.ToString();
    }
}
