using System.Numerics;
using System.Text.Json.Nodes;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Source2.Textures;
using ValveResourceFormat.Serialization.VfxEval;
using ValveResourceFormat.Utils;
using static DeadlockTools.Source2.Export.GltfPictures;

namespace DeadlockTools.Source2.Export;

/// <summary>A texture of the game: its pixels, and the average colour the game stores with it, as light.</summary>
internal sealed record GameTexture(PngPicture Picture, Vector3 Average);

/// <summary>
/// Gives the surfaces the colours the game's pbr.vfx shows (GetCitadelAlbedo). The glTF exporter writes the colour
/// texture as it is on disk, without the material's contrast, saturation, brightness and tint. It also writes the
/// colours painted on the mesh as the game stores them, but glTF reads those as light: Lady Geist's arm, McGinnis's metal
/// and every other painted part came out pale. The game paints only as far as the material's tint mask lets it.
/// </summary>
internal static class GltfColors
{
    /// <summary>Corrects the pictures and the painted colours in the package.</summary>
    /// <param name="read">Reads one of the game's textures.</param>
    /// <param name="paint">The average painted colour, as light, of every material that has any.</param>
    /// <returns>True when the glTF changed.</returns>
    public static bool UseGameColors(JsonNode gltf, string folder, Func<string, GameTexture> read, List<string> warnings, CancellationToken ct,
        out IReadOnlyDictionary<int, Vector3> paint)
    {
        var parts = Parts(gltf);
        var buffers = new GltfBuffers(gltf, folder);
        var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var written = new Dictionary<string, int>(StringComparer.Ordinal);
        var painted = new Dictionary<int, Vector3>();
        var leftOut = false;
        paint = painted;
        foreach (var (i, name, material, game) in HeroMaterials(gltf))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var maskPath = Texture(game, "g_tTintMask") ?? Texture(game, "g_tTintMaskRimLightMask");
                PngPicture? mask = null;
                PngPicture? Mask() => mask ??= maskPath is null ? null : read(maskPath).Picture;

                if (material["pbrMetallicRoughness"]?["baseColorTexture"] is JsonObject color)
                {
                    var correction = Vector(game["VectorParams"]?["g_vAlbedoContrastSaturationBrightness1"], Vector3.One);
                    var tint = Vector(game["VectorParams"]?["g_vColorTint1"], Vector3.One);
                    var mode = (int?)game["IntParams"]?["g_nTextureColorTintMode1"] ?? 0;
                    if (correction != Vector3.One || tint != Vector3.One || mode == 2)
                    {
                        var old = PictureFile(gltf, color);
                        var isMasked = Switch(game, "g_bMaskColorTint1", true);
                        var average = correction.X == 1f ? Vector3.Zero : read(Texture(game, "g_tColor") ?? throw new InvalidDataException("its colour texture has no name.")).Average;
                        var key = $"{old}|{correction}|{tint}|{mode}|{(isMasked ? maskPath : "")}";
                        if (!written.TryGetValue(key, out var texture))
                        {
                            var file = $"{Path.GetFileNameWithoutExtension(name)}_color_{i}.png";
                            var picture = PngPicture.Load(Path.Combine(folder, old));
                            Correct(picture, correction, average, tint, mode, isMasked && (tint != Vector3.One || mode == 2) ? Mask() : null)
                                .Save(Path.Combine(folder, file), hasAlpha: ((string?)material["alphaMode"] ?? "OPAQUE") != "OPAQUE");
                            written[key] = texture = AddTexture(gltf, color, file);
                        }

                        color["index"] = texture;
                        replaced.Add(old);
                    }
                }

                var strength = Number(game, "g_fVertexColorStrength1", 1f);
                var place = TexturePlace.Of(game, "Albedo");
                var (sum, area) = (Vector3.Zero, 0f);
                var made = new Dictionary<(int, int), (int? To, float[] Colors)>();
                foreach (var part in parts.GetValueOrDefault(i) ?? [])
                {
                    var attributes = part["attributes"]!.AsObject();
                    var from = (int)attributes["COLOR_0"]!;
                    var coordinates = (int?)attributes["TEXCOORD_0"] ?? -1;
                    if (!made.TryGetValue((from, coordinates), out var paints))
                    {
                        var tintMask = Switch(game, "g_bMaskVertexColorTint1", true) ? Mask() : null;
                        var stored = buffers.Read(from, 4);
                        var uv = tintMask is null || coordinates < 0 ? null : buffers.Read(coordinates, 2);
                        var any = false;
                        for (var v = 0; v < stored.Length; v += 4)
                        {
                            var amount = strength;
                            if (uv is not null)
                            {
                                var at = place.Apply(uv[v / 2], uv[v / 2 + 1]);
                                amount *= tintMask!.Rgba[tintMask.At(at.X, at.Y)] / 255f;
                            }

                            var light = Vector3.Lerp(Vector3.One, ColorSpace.SrgbGammaToLinear(new Vector3(stored[v], stored[v + 1], stored[v + 2])), amount);
                            (stored[v], stored[v + 1], stored[v + 2]) = (light.X, light.Y, light.Z);
                            any |= Vector3.Distance(light, Vector3.One) > 0.004f || stored[v + 3] < 0.996f;
                        }

                        // Paint that changes nothing is left out: every program would multiply by white.
                        made[(from, coordinates)] = paints = (any ? buffers.Add(stored) : null, stored);
                    }

                    AddPaint(buffers, part, paints.Colors, ref sum, ref area);
                    if (paints.To is { } accessor)
                    {
                        attributes["COLOR_0"] = accessor;
                    }
                    else
                    {
                        attributes.Remove("COLOR_0");
                        leftOut = true;
                    }
                }

                if (area > 0f)
                {
                    painted[i] = sum / area;
                }
            }
            catch (Exception e) when (e is InvalidDataException or IOException or AssetFailureException)
            {
                warnings.Add($"The colours of material {name} are not adjusted as in the game: {e.Message}");
            }
        }

        buffers.Save();
        RemoveUnused(gltf, folder, replaced);
        return replaced.Count > 0 || buffers.HasNew || leftOut;
    }

    /// <summary>
    /// pbr.vfx: contrast around the texture's average, saturation and brightness, then the tint where the mask is.
    /// Opacity stays as it is.
    /// </summary>
    internal static PngPicture Correct(PngPicture color, Vector3 contrastSaturationBrightness, Vector3 average, Vector3 tint, int tintMode, PngPicture? mask)
    {
        // Both functions hand back the matrix the shader multiplies from the right; turned around it suits Vector3.Transform.
        var correct = Matrix4x4.Transpose(VfxEvalFunctions.MatrixColorCorrect2(contrastSaturationBrightness, average));
        var tinted = Matrix4x4.Transpose(VfxEvalFunctions.MatrixColorTint3(ColorSpace.SrgbGammaToLinear(tint), 0.85f, tintMode));
        var tints = tint != Vector3.One || tintMode == 2;

        // A plain colour under a mask with a pattern needs the mask's size.
        var (width, height) = mask is not null && mask.Width > color.Width ? (mask.Width, mask.Height) : (color.Width, color.Height);
        var result = new byte[width * height * 4];
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var (u, v) = ((x + 0.5f) / width, (y + 0.5f) / height);
                var at = color.At(u, v);
                var light = Vector3.Max(Vector3.Transform(color.Linear(at), correct), Vector3.Zero);
                if (tints)
                {
                    light = Vector3.Lerp(light, Vector3.Transform(light, tinted), mask is null ? 1f : mask.Rgba[mask.At(u, v)] / 255f);
                }

                PngPicture.Store(result, (y * width + x) * 4, light, color.Rgba[at + 3] / 255f);
            }
        });

        return new PngPicture(width, height, result);
    }

    /// <summary>
    /// Adds a part's painted colours to a sum, each as much as the surface it covers. Parts share one list of corners, so only
    /// its own triangles count: the average of the whole list made Mirage's brass lamp glow pink.
    /// </summary>
    private static void AddPaint(GltfBuffers buffers, JsonNode part, float[] colors, ref Vector3 sum, ref float area)
    {
        if (part["indices"] is not { } indices || part["attributes"]!["POSITION"] is not { } positions)
        {
            return;
        }

        var corners = buffers.ReadWhole((int)indices);
        var places = buffers.Read((int)positions, 3);
        for (var t = 0; t + 2 < corners.Length; t += 3)
        {
            var (a, b, c) = (corners[t], corners[t + 1], corners[t + 2]);
            var size = Vector3.Cross(At(places, b, 3) - At(places, a, 3), At(places, c, 3) - At(places, a, 3)).Length();
            sum += (At(colors, a, 4) + At(colors, b, 4) + At(colors, c, 4)) / 3f * size;
            area += size;
        }

        static Vector3 At(float[] numbers, int corner, int size) => new(numbers.AsSpan(corner * size, 3));
    }

    /// <summary>Every painted part, by material.</summary>
    private static Dictionary<int, List<JsonNode>> Parts(JsonNode gltf) =>
        (gltf["meshes"]?.AsArray() ?? [])
            .SelectMany(static mesh => mesh?["primitives"]?.AsArray() ?? [])
            .Where(static part => part?["material"] is not null && part["attributes"]?["COLOR_0"] is not null)
            .GroupBy(static part => (int)part!["material"]!, static part => part!)
            .ToDictionary(static group => group.Key, static group => group.ToList());
}
