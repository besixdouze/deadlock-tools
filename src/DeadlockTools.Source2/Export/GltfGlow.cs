using System.Numerics;
using System.Text.Json.Nodes;
using DeadlockTools.Source2.Textures;
using static DeadlockTools.Source2.Export.GltfPictures;

namespace DeadlockTools.Source2.Export;

/// <summary>
/// Makes glowing materials glow the way the game's pbr.vfx does. There the light is the surface's own colour, times the
/// mask, times a strength. The glTF exporter writes the mask and the tint only, at full strength, so Viscous (a white
/// mask, strength 0.02) came out plain white instead of green. Every glowing material gets a picture of its light. The
/// glow also takes the place of the surface's own colour: the liquid in Harrow's syringe is orange, but red where it
/// glows, which is everywhere.
/// A picture holds light up to 1, so a stronger glow is brought down to 1 in its own hue; the game's strength is in the
/// material's extras. A glow can have another tint at the edges; here it is the average over all angles. Scrolling and
/// detail textures have no place in glTF.
/// </summary>
internal static class GltfGlow
{
    /// <summary>Writes the light pictures into the package and points the materials at them. Returns how many changed.</summary>
    /// <param name="paint">The average colour painted on a material's parts, which the surface takes; see <see cref="GltfColors"/>.</param>
    public static int UseGameLight(JsonNode gltf, string folder, IReadOnlyDictionary<int, Vector3> paint, List<string> warnings, CancellationToken ct)
    {
        var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var (i, name, material, game) in HeroMaterials(gltf))
        {
            ct.ThrowIfCancellationRequested();
            if (material["emissiveTexture"] is not { } glow)
            {
                continue;
            }

            try
            {
                var stem = Path.GetFileNameWithoutExtension(name);
                var maskFile = PictureFile(gltf, glow);
                var surface = material["pbrMetallicRoughness"];
                var baseColor = surface?["baseColorTexture"] as JsonObject;
                var glowing = new Glow(
                    Vector(game["VectorParams"]?["g_vSelfIllumTint1"], Vector3.One),
                    Number(game, "g_flSelfIllumScale1", 0f),
                    Number(game, "g_flSelfIllumAlbedoFactor1", 1f),
                    AverageEdge(Vector(game["VectorParams"]?["g_vSelfIllumFresnelMaskTint1"], Vector3.One), Number(game, "g_flSelfIllumFresnelMaskExponent1", 5f),
                        game["VectorParams"]?["g_vSelfIllumFresnelMaskRange1"] is JsonArray { Count: >= 2 } range ? new Vector2((float)range[0]!, (float)range[1]!) : Vector2.UnitY),
                    IsAdded: Switch(game, "F_ADDITIVE_BLEND"));
                var (light, lit) = Light(PngPicture.Load(Path.Combine(folder, maskFile)), baseColor is null ? null : PngPicture.Load(Path.Combine(folder, PictureFile(gltf, baseColor))),
                    Vector(surface?["baseColorFactor"], Vector3.One) * paint.GetValueOrDefault(i, Vector3.One), glowing);

                var file = $"{stem}_glow_{i}.png";
                light.Save(Path.Combine(folder, file), hasAlpha: false);
                material["emissiveTexture"] = new JsonObject { ["index"] = AddTexture(gltf, glow, file) };
                material["emissiveFactor"] = new JsonArray(1f, 1f, 1f);
                replaced.Add(maskFile);
                if (lit is not null && baseColor is not null)
                {
                    var old = PictureFile(gltf, baseColor);
                    file = $"{stem}_lit_{i}.png";
                    lit.Save(Path.Combine(folder, file), hasAlpha: ((string?)material["alphaMode"] ?? "OPAQUE") != "OPAQUE");
                    baseColor["index"] = AddTexture(gltf, baseColor, file);
                    replaced.Add(old);
                }

                count++;
            }
            catch (Exception e) when (e is InvalidDataException or IOException)
            {
                warnings.Add($"The glow of material {name} is the plain mask, not the game's light: {e.Message}");
            }
        }

        RemoveUnused(gltf, folder, replaced);
        return count;
    }

    /// <summary>What the material says about its glow.</summary>
    /// <param name="Tint">The glow's colour, as light: the shader reads these numbers as they are.</param>
    /// <param name="FromSurface">How far the surface colours the tint, 0 to 1.</param>
    /// <param name="Edge">The tint of the edges, averaged with the plain middle; see <see cref="AverageEdge"/>.</param>
    /// <param name="IsAdded">Whether the part only adds its light to what lies behind it. The game cuts off what is too bright before
    /// it adds it, so Infernus's orange flames, ten times as strong, add yellow.</param>
    internal readonly record struct Glow(Vector3 Tint, float Strength, float FromSurface, Vector3 Edge, bool IsAdded = false);

    /// <summary>pbr.vfx: the tint, coloured by the surface as far as the material says, takes the surface's place under the mask.</summary>
    /// <param name="colorFactor">What every program multiplies the surface's picture with.</param>
    /// <returns>The light, and the surface where the glow changes it (null when it stays as it is).</returns>
    internal static (PngPicture Light, PngPicture? Surface) Light(PngPicture mask, PngPicture? color, Vector3 colorFactor, Glow glow)
    {
        var (width, height) = color is null || mask.Width >= color.Width ? (mask.Width, mask.Height) : (color.Width, color.Height);
        var light = new byte[width * height * 4];
        var surface = new byte[light.Length];
        var cover = Math.Clamp(glow.Strength, 0f, 1f);
        var without = Vector3.Max(colorFactor, new Vector3(0.001f));
        var changed = false;
        Parallel.For(0, height, y =>
        {
            var differs = false;
            for (var x = 0; x < width; x++)
            {
                var to = (y * width + x) * 4;
                var m = mask.Rgba[At(mask, x, y)] / 255f;
                var from = color is null ? 0 : At(color, x, y);
                var own = colorFactor * (color?.Linear(from) ?? Vector3.One);
                var lit = Vector3.Lerp(own * Vector3.Lerp(Vector3.One, glow.Edge, m), Vector3.Lerp(glow.Tint, glow.Tint * own, glow.FromSurface) * glow.Edge, m * cover);
                if (color is not null)
                {
                    if (m > 0f)
                    {
                        PngPicture.Store(surface, to, lit / without, color.Rgba[from + 3] / 255f);
                        differs |= Math.Abs(surface[to] - color.Rgba[from]) > 2 || Math.Abs(surface[to + 1] - color.Rgba[from + 1]) > 2 || Math.Abs(surface[to + 2] - color.Rgba[from + 2]) > 2;
                    }
                    else
                    {
                        color.Rgba.AsSpan(from, 4).CopyTo(surface.AsSpan(to));
                    }
                }

                lit *= m * glow.Strength;
                lit = glow.IsAdded ? Vector3.Min(lit, Vector3.One) : lit / MathF.Max(1f, MathF.Max(lit.X, MathF.Max(lit.Y, lit.Z)));
                PngPicture.Store(light, to, lit, 1f);
            }

            if (differs)
            {
                Volatile.Write(ref changed, true);
            }
        });

        return (new PngPicture(width, height, light), changed ? new PngPicture(width, height, surface) : null);

        int At(PngPicture picture, int x, int y) => (y * picture.Height / height * picture.Width + x * picture.Width / width) * 4;
    }

    /// <summary>
    /// pbr.vfx: glow keeps its colour where the surface faces the camera and takes this tint at the edges, by the cosine to a
    /// power, between the two ends of a range. The average over a round shape, by the area each angle takes up in the picture.
    /// </summary>
    internal static Vector3 AverageEdge(Vector3 tint, float power, Vector2 range)
    {
        const int Steps = 256;
        var facing = 0f;
        for (var i = 0; tint != Vector3.One && i < Steps; i++)
        {
            var cosine = (i + 0.5f) / Steps;
            var place = MathF.Pow(cosine, power);
            facing += 2f * cosine / Steps * (range.Y == range.X ? (place > range.X ? 1f : 0f) : Math.Clamp((place - range.X) / (range.Y - range.X), 0f, 1f));
        }

        return Vector3.Lerp(tint, Vector3.One, tint == Vector3.One ? 1f : Math.Clamp(facing, 0f, 1f));
    }
}
