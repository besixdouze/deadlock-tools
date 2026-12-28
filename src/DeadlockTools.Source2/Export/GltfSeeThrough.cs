using System.Numerics;
using System.Text.Json.Nodes;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Source2.Textures;
using static DeadlockTools.Source2.Export.GltfPictures;

namespace DeadlockTools.Source2.Export;

/// <summary>
/// Makes glass and other see-through parts as clear as the game's pbr.vfx draws them. The glTF exporter writes glass as
/// a solid white surface and leaves out how faint a material is, so Paige's glasses, which add 7% of white light, came
/// out as white discs. glTF, like most programs, only knows covering: a part's own colour over what lies behind it. The
/// game has two more ways, light added on top and glass that colours what shows through; both become the cover that
/// looks closest. How clear a part is can change with the angle in the game; here it is the average over all angles.
/// </summary>
internal static class GltfSeeThrough
{
    /// <summary>The least and the most a glass part covers: enough for its reflections to show, never so much that nothing shows through.</summary>
    private const float LeastGlass = 0.15f;
    private const float MostGlass = 0.75f;

    /// <summary>Writes the pictures with the new opacity. Runs last: light and glass both start from the surface's own colour.</summary>
    /// <returns>True when the glTF changed.</returns>
    public static bool UseGameOpacity(JsonNode gltf, string folder, Func<string, GameTexture> read, List<string> warnings, CancellationToken ct)
    {
        var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var (i, name, material, game) in HeroMaterials(gltf))
        {
            ct.ThrowIfCancellationRequested();
            var isGlass = Switch(game, "F_GLASS");
            var isClear = Switch(game, "F_TRANSLUCENT");
            if ((!isGlass && !isClear) || material["pbrMetallicRoughness"] is not { } surface || surface["baseColorTexture"] is not JsonObject color)
            {
                continue;
            }

            try
            {
                var old = PictureFile(gltf, color);
                var picture = PngPicture.Load(Path.Combine(folder, old));
                var stem = Path.GetFileNameWithoutExtension(name);
                if (isGlass)
                {
                    var glass = Texture(game, "g_tGlass") is { } path ? read(path).Picture : throw new InvalidDataException("its glass mask has no name.");
                    var metal = surface["metallicRoughnessTexture"] is { } shine ? PngPicture.Load(Path.Combine(folder, PictureFile(gltf, shine))) : null;
                    Use(Glass(picture, glass, metal, (float?)surface["metallicFactor"] ?? 1f), color, "color");
                    material["alphaMode"] = "BLEND";
                }
                else if (Switch(game, "F_ADDITIVE_BLEND"))
                {
                    var glow = material["emissiveTexture"] as JsonObject;
                    var (cover, light) = Added(picture, glow is null ? null : PngPicture.Load(Path.Combine(folder, PictureFile(gltf, glow))));
                    Use(cover, color, "color");
                    if (glow is not null)
                    {
                        Use(light!, glow, "glow");
                    }
                }

                if (isClear)
                {
                    var factor = Vector(surface["baseColorFactor"], Vector3.One);
                    var opacity = Math.Clamp(Number(game, "g_flOpacityScale1", 1f) * AverageFade(Number(game, "g_flAlphaAnglePower1", 0f)), 0f, 1f);
                    surface["baseColorFactor"] = new JsonArray(factor.X, factor.Y, factor.Z, opacity);
                }

                changed = true;

                void Use(PngPicture made, JsonObject slot, string kind)
                {
                    replaced.Add(PictureFile(gltf, slot));
                    var file = $"{stem}_clear_{kind}_{i}.png";
                    made.Save(Path.Combine(folder, file), hasAlpha: kind == "color");
                    slot["index"] = AddTexture(gltf, slot, file);
                }
            }
            catch (Exception e) when (e is InvalidDataException or IOException or AssetFailureException)
            {
                warnings.Add($"Material {name} is not as see-through as in the game: {e.Message}");
            }
        }

        RemoveUnused(gltf, folder, replaced);
        return changed;
    }

    /// <summary>
    /// pbr.vfx: glass has no colour of its own; what lies behind it shows through multiplied by the surface's colour. A
    /// cover does the same over something as bright as itself when it holds what the darkest channel swallows. Metal is
    /// never clear, and neither is what the mask leaves out.
    /// </summary>
    internal static PngPicture Glass(PngPicture color, PngPicture glass, PngPicture? metal, float metalFactor) => color.Map((u, v, albedo, _) =>
    {
        var amount = glass.Rgba[glass.At(u, v)] / 255f * (1f - (metal is null ? metalFactor : metal.Rgba[metal.At(u, v) + 2] / 255f * metalFactor));
        var darkest = MathF.Min(albedo.X, MathF.Min(albedo.Y, albedo.Z));
        var swallowed = 1f - darkest;
        var own = swallowed <= 0f ? Vector3.Zero : (albedo - new Vector3(darkest)) / swallowed;
        var cover = amount * Math.Clamp(swallowed, LeastGlass, MostGlass);
        var solid = 1f - amount;
        return (((albedo * solid) + (own * cover)) / (solid + cover), solid + cover);
    });

    /// <summary>
    /// pbr.vfx: the part's light, times its opacity, on top of what lies behind it. A cover takes some of that away, so it is
    /// made as thin as it can be: full colour, and only as much of it as the light needs.
    /// </summary>
    internal static (PngPicture Color, PngPicture? Glow) Added(PngPicture color, PngPicture? glow)
    {
        // The larger picture sets the size, so both keep their detail.
        var size = glow is not null && glow.Width > color.Width ? glow : color;
        var cover = size.Map((u, v, _, _) =>
        {
            var at = color.At(u, v);
            var (own, light) = (color.Linear(at), glow?.Linear(glow.At(u, v)) ?? Vector3.Zero);
            var most = Strongest(own, light);
            return (most <= 0f ? Vector3.Zero : own / most, color.Rgba[at + 3] / 255f * most);
        });
        return (cover, glow is null ? null : size.Map((u, v, _, _) =>
        {
            var light = glow.Linear(glow.At(u, v));
            var most = Strongest(color.Linear(color.At(u, v)), light);
            return (most <= 0f ? Vector3.Zero : light / most, 1f);
        }));

        static float Strongest(Vector3 own, Vector3 light)
        {
            var most = Vector3.Max(own, light);
            return MathF.Max(most.X, MathF.Max(most.Y, most.Z));
        }
    }

    /// <summary>
    /// pbr.vfx fades a part by the cosine between it and the camera to this power, or by one minus that cosine when the power
    /// is negative. The average over a round shape, by the area each angle takes up in the picture.
    /// </summary>
    internal static float AverageFade(float power) => power >= 0f ? 2f / (power + 2f) : 2f / ((1f - power) * (2f - power));
}
