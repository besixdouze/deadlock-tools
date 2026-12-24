using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using DeadlockTools.Core;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Maps;
using SkiaSharp;

namespace DeadlockTools.Source2.Maps;

/// <summary>
/// Draws a map as seen from straight above, out of the geometry, colours and tints an export of it has. The game holds
/// no such picture, only the plan on its minimap.
/// </summary>
internal sealed class MapTopView(MapArchive archive)
{
    /// <summary>One pixel of the picture covers more ground than a texel of these does.</summary>
    private const int TextureSize = 64;

    /// <summary>Higher and lower than anything in a map.</summary>
    private const float Extent = 16384f;

    /// <summary>A decal lies this close to its surface, in game units.</summary>
    private const float DecalReach = 24f;

    /// <summary>Glass and fences this see-through do not hide what is under them.</summary>
    private const float SeeThrough = 0.4f;

    /// <summary>Linear. No painted thing is this dark all over.</summary>
    private const float AlmostBlack = 0.002f;

    /// <summary>
    /// A square with a smaller share of the map's triangles than this is a stray piece, not part of what is shown.
    /// Midtown's busiest square outside its minimap holds 0.2 %, Hero Testing's 2.3 %.
    /// </summary>
    private const double StrayShare = 0.005;

    private readonly MapMaterialReader materials = new(archive);
    private readonly MapPictureMemory pictures = new();
    private readonly ConcurrentDictionary<SurfaceKey, Drawn> surfaces = new();

    /// <summary>A surface ready to draw with.</summary>
    /// <param name="IsLightBlocker">
    /// Plain, solid black: the sheets that keep light out of buildings. Players never see them from outside, and from
    /// above they would hide the rooms.
    /// </param>
    private sealed record Drawn(MapSurface Surface, SurfacePicture Picture, float TintAmount, bool IsLightBlocker);

    /// <summary>Half of the processor: the app goes on meanwhile.</summary>
    private static int Threads => Math.Max(1, Environment.ProcessorCount / 2);

    /// <param name="corners">Ground to show in any case, such as what the minimap covers.</param>
    /// <param name="height">Of the picture, in pixels.</param>
    public MapOverview Draw((Vector3 Low, Vector3 High)? corners, int height, IProgress<JobProgress> progress, CancellationToken ct)
    {
        progress.Report(new JobProgress("Reading map"));
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Threads, CancellationToken = ct };
        var models = MapReader.Read(archive, [], ct);
        var textures = new MapTextures(archive, pictures, TextureSize);
        // Whole squares, so that the picture fits the grid people pick from. Some minimaps leave a part of the map out.
        var amounts = Measure(models, textures, parallel, progress);
        if (amounts.IsEmpty)
        {
            throw new AssetFailureException(FailureKind.ExportConversion, archive.Map.Id, $"{archive.Map.Name} has nothing to draw.");
        }

        var ground = MapGround.Around(amounts, StrayShare);
        if (corners is { } known)
        {
            ground = ground.With(new MapGround(known.Low.X, known.Low.Y, known.High.X, known.High.Y));
        }


        var canvas = new TopDownCanvas(ground.West, ground.South, ground.East, ground.North, height, -Extent, Extent);
        var decals = new ConcurrentBag<int>();
        MapPackageExporter.Each(models, parallel, "Drawing", progress, i =>
        {
            if (DrawModel(models[i], canvas, textures, decalsOnly: false, ct))
            {
                decals.Add(i);
            }
        });

        // They lie on what the first round drew.
        var marked = decals.Order().Select(i => models[i]).ToList();
        MapPackageExporter.Each(marked, parallel, "Decals", progress, i => DrawModel(marked[i], canvas, textures, decalsOnly: true, ct));

        progress.Report(new JobProgress("Lighting"));
        return new MapOverview(Encode(canvas.Finish(ct), canvas.Width, canvas.Height), ground.West, ground.South, ground.East, ground.North, InColor: true);
    }

    /// <returns>Whether the model has decals, which this round left out.</returns>
    private bool DrawModel(MapModel model, TopDownCanvas canvas, MapTextures textures, bool decalsOnly, CancellationToken ct)
    {
        using var reader = MapModelReader.Open(archive, model.Path, model.Placements[0].Pieces is not null, materials, textures);
        var hasDecals = false;
        foreach (var placement in model.Placements)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var draw in reader?.Draws(placement) ?? [])
            {
                hasDecals |= draw.Material.IsDecal;
                if (draw.Material.IsBackdrop || draw.Material.IsDecal != decalsOnly)
                {
                    continue;
                }

                var vertices = reader!.Streams(draw);
                foreach (var part in reader.Parts(draw))
                {
                    DrawPart(draw, vertices, part, canvas, textures);
                }
            }
        }

        return hasDecals;
    }

    private void DrawPart(in PlacedDraw draw, VertexStreams vertices, MeshPart part, TopDownCanvas canvas, MapTextures textures)
    {
        var material = draw.Material;
        var (surface, picture, tintAmount, isLightBlocker) = surfaces.GetOrAdd(part.Surface, key => Prepare(key, material, textures));
        if (isLightBlocker)
        {
            return;
        }

        var toWorld = draw.Transform;
        var turn = Matrix4x4.Invert(toWorld, out var inverse) ? Matrix4x4.Transpose(inverse) : toWorld;
        var stretch = MapPackageExporter.StretchOf(toWorld);
        var tints = MapPackageExporter.Colors(draw, vertices, part, tintAmount);
        var corners = new GroundCorner[part.Vertices.Length];
        for (var i = 0; i < corners.Length; i++)
        {
            var v = part.Vertices[i];
            var position = Vector3.Transform(vertices.Position[v], toWorld);
            var uv = part.Sides is { } sides && sides[i] != 0
                ? MapPackageExporter.PlanarUv(position, sides[i], surface.Uv)
                : MapPackageExporter.MeshUv(vertices.Uv[v], stretch, surface.Uv);
            var tint = new Vector3((ushort)tints[i], (ushort)(tints[i] >> 16), (ushort)(tints[i] >> 32)) / 65535f;
            corners[i] = new GroundCorner(position, Vector3.TransformNormal(vertices.Normal[v], turn), uv, tint);
        }

        // A mirrored piece turns its triangles inside out.
        var mirrored = toWorld.GetDeterminant() < 0f;
        for (var i = 0; i + 2 < part.Indices.Length; i += 3)
        {
            ref readonly var a = ref corners[part.Indices[i]];
            ref readonly var b = ref corners[part.Indices[mirrored ? i + 2 : i + 1]];
            ref readonly var c = ref corners[part.Indices[mirrored ? i + 1 : i + 2]];
            if (material.IsDecal)
            {
                canvas.Cover(a, b, c, picture, DecalReach);
                continue;
            }

            canvas.Draw(a, b, c, picture);
            if (material.DoubleSided)
            {
                canvas.Draw(a, c, b, picture);
            }
        }
    }

    private Drawn Prepare(SurfaceKey key, MapMaterial material, MapTextures textures)
    {
        var surface = material.Layers[key.Layer];
        var color = surface.Window is { } window ? textures.Window(window).Color : textures.Color(surface.Color);
        var picture = color.File is null ? Plain(color.Plain) : pictures[color.File];
        // The alpha of an opaque surface may hold its tint mask.
        var cutoff = color.MaskInAlpha || material.IsDecal ? 0f : material.Alpha switch
        {
            SurfaceAlpha.Mask => material.AlphaCutoff,
            SurfaceAlpha.Blend => SeeThrough / Math.Max(material.Opacity, 0.01f),
            _ => 0f,
        };
        var isLightBlocker = color.File is null && material.Alpha == SurfaceAlpha.Opaque && color.Plain.AsVector3().Length() < AlmostBlack;
        return new Drawn(surface, picture with { Cutoff = cutoff }, MapPackageExporter.TintAmountOf(surface, color), isLightBlocker);
    }

    private static SurfacePicture Plain(Vector4 linear)
    {
        static byte Gamma(float value) => (byte)MathF.Round(Math.Clamp(ValveResourceFormat.Utils.ColorSpace.SrgbLinearToGamma(new Vector3(value)).X, 0f, 1f) * 255f);
        return new SurfacePicture(1, 1, [Gamma(linear.X), Gamma(linear.Y), Gamma(linear.Z), (byte)MathF.Round(Math.Clamp(linear.W, 0f, 1f) * 255f)]);
    }

    /// <summary>How many triangles each square holds.</summary>
    private ConcurrentDictionary<MapSquare, long> Measure(List<MapModel> models, MapTextures textures, ParallelOptions parallel, IProgress<JobProgress> progress)
    {
        var triangles = new ConcurrentDictionary<MapSquare, long>();
        MapPackageExporter.Each(models, parallel, "Measuring", progress, i =>
        {
            using var reader = MapModelReader.Open(archive, models[i].Path, models[i].Placements[0].Pieces is not null, materials, textures);
            foreach (var draw in models[i].Placements.SelectMany(p => reader?.Draws(p) ?? []).Where(static d => !d.Material.IsBackdrop))
            {
                var vertices = reader!.Streams(draw);
                foreach (var part in reader.Parts(draw))
                {
                    var middle = part.Vertices.Aggregate(Vector3.Zero, (sum, v) => sum + vertices.Position[v]) / part.Vertices.Length;
                    var place = Vector3.Transform(middle, draw.Transform);
                    triangles.AddOrUpdate(MapRules.SquareOf(place.X, place.Y), part.Indices.Length / 3, (_, n) => n + (part.Indices.Length / 3));
                }
            }
        });
        return triangles;
    }

    private static byte[] Encode(byte[] rgba, int width, int height)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Webp, 88);
        return data.ToArray();
    }
}
