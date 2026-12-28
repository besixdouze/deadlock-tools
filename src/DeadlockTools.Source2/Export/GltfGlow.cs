using System.Numerics;
using System.Text.Json.Nodes;
using DeadlockTools.Source2.Textures;
using ValveResourceFormat.Utils;

namespace DeadlockTools.Source2.Export;

/// <summary>
/// Makes glowing materials glow the way the game's pbr.vfx does. There the light is the surface's own colour, times the
/// mask, times a strength. The glTF exporter writes the mask and the tint only, at full strength, so Viscous (a white
/// mask, strength 0.02) came out plain white instead of green. Every glowing material gets a picture of its light.
/// A picture holds light up to 1, so a stronger glow is brought down to 1 in its own hue; the game's strength is in the
/// material's extras. What changes with the view or with time (fresnel tint, scrolling, detail textures) has no place
/// in glTF.
/// </summary>
internal static class GltfGlow
{
    private static readonly float[] Linear = [.. Enumerable.Range(0, 256).Select(static i => ColorSpace.SrgbGammaToLinear(new Vector3(i / 255f)).X)];

    /// <summary>Writes the light pictures into the package and points the materials at them. Returns how many changed.</summary>
    public static int UseGameLight(JsonNode gltf, string folder, List<string> warnings, CancellationToken ct)
    {
        var materials = (gltf["materials"]?.AsArray() ?? []).OfType<JsonNode>().ToList();
        var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        for (var i = 0; i < materials.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var material = materials[i];
            var game = material["extras"]?["vmat"];
            if (material["emissiveTexture"] is not { } glow || (string?)game?["ShaderName"] != "pbr.vfx")
            {
                continue;
            }

            var name = (string?)material["name"] ?? $"material_{i}";
            try
            {
                var maskFile = PictureFile(gltf, glow);
                var surface = material["pbrMetallicRoughness"];
                var color = surface?["baseColorTexture"] is { } baseColor ? PngPicture.Load(Path.Combine(folder, PictureFile(gltf, baseColor))) : null;
                var light = Light(PngPicture.Load(Path.Combine(folder, maskFile)), color, Vector(surface?["baseColorFactor"], Vector3.One),
                    ColorSpace.SrgbGammaToLinear(Vector(game["VectorParams"]?["g_vSelfIllumTint1"], Vector3.One)),
                    (float?)game["FloatParams"]?["g_flSelfIllumScale1"] ?? 0f,
                    (float?)game["FloatParams"]?["g_flSelfIllumAlbedoFactor1"] ?? 1f);

                var file = $"{Path.GetFileNameWithoutExtension(name)}_glow_{i}.png";
                light.Save(Path.Combine(folder, file), hasAlpha: false);
                material["emissiveTexture"] = new JsonObject { ["index"] = AddTexture(gltf, glow, file) };
                material["emissiveFactor"] = new JsonArray(1f, 1f, 1f);
                replaced.Add(maskFile);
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

    /// <summary>pbr.vfx: the tint, coloured by the surface as far as the material says, takes the surface's place under the mask.</summary>
    internal static PngPicture Light(PngPicture mask, PngPicture? color, Vector3 colorFactor, Vector3 tint, float strength, float fromSurface)
    {
        var (width, height) = color is null || mask.Width >= color.Width ? (mask.Width, mask.Height) : (color.Width, color.Height);
        var result = new byte[width * height * 4];
        var cover = Math.Clamp(strength, 0f, 1f);
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var m = mask.Rgba[At(mask, x, y)] / 255f;
                var surface = colorFactor;
                if (color is not null)
                {
                    var c = At(color, x, y);
                    surface *= new Vector3(Linear[color.Rgba[c]], Linear[color.Rgba[c + 1]], Linear[color.Rgba[c + 2]]);
                }

                var lit = Vector3.Lerp(surface, Vector3.Lerp(tint, tint * surface, fromSurface), m * cover) * (m * strength);
                lit /= MathF.Max(1f, MathF.Max(lit.X, MathF.Max(lit.Y, lit.Z)));
                var stored = ColorSpace.SrgbLinearToGamma(Vector3.Clamp(lit, Vector3.Zero, Vector3.One));
                var at = (y * width + x) * 4;
                result[at] = (byte)MathF.Round(stored.X * 255f);
                result[at + 1] = (byte)MathF.Round(stored.Y * 255f);
                result[at + 2] = (byte)MathF.Round(stored.Z * 255f);
                result[at + 3] = 255;
            }
        });

        return new PngPicture(width, height, result);

        int At(PngPicture picture, int x, int y) => (y * picture.Height / height * picture.Width + x * picture.Width / width) * 4;
    }

    private static string PictureFile(JsonNode gltf, JsonNode use)
    {
        var image = gltf["images"]![(int)gltf["textures"]![(int)use["index"]!]!["source"]!]!;
        return Uri.UnescapeDataString((string?)image["uri"] ?? throw new InvalidDataException("its picture is not a file."));
    }

    private static Vector3 Vector(JsonNode? numbers, Vector3 missing) =>
        numbers is JsonArray { Count: >= 3 } list ? new Vector3((float)list[0]!, (float)list[1]!, (float)list[2]!) : missing;

    /// <summary>A texture for the new file, sampled like the one it replaces.</summary>
    private static int AddTexture(JsonNode gltf, JsonNode old, string file)
    {
        var images = gltf["images"]!.AsArray();
        var textures = gltf["textures"]!.AsArray();
        images.Add(new JsonObject { ["name"] = Path.GetFileNameWithoutExtension(file), ["uri"] = Uri.EscapeDataString(file) });
        var texture = textures[(int)old["index"]!]!.DeepClone().AsObject();
        texture["name"] = Path.GetFileNameWithoutExtension(file);
        texture["source"] = images.Count - 1;
        textures.Add(texture);
        return textures.Count - 1;
    }

    /// <summary>
    /// Deletes masks no material uses any more, and takes them out of the lists. Everything behind them moves up, so
    /// the numbers that point into the lists change too.
    /// </summary>
    private static void RemoveUnused(JsonNode gltf, string folder, HashSet<string> files)
    {
        if (files.Count == 0)
        {
            return;
        }

        var uses = new List<JsonObject>();
        foreach (var material in gltf["materials"]!.AsArray())
        {
            Collect(material, uses);
        }

        var images = gltf["images"]!.AsArray();
        var textures = gltf["textures"]!.AsArray();
        var used = uses.Select(static u => (int)u["index"]!).ToHashSet();
        for (var i = textures.Count - 1; i >= 0; i--)
        {
            var source = (int)textures[i]!["source"]!;
            if (used.Contains(i) || !files.Contains(Uri.UnescapeDataString((string?)images[source]!["uri"] ?? "")))
            {
                continue;
            }

            textures.RemoveAt(i);
            foreach (var use in uses.Where(u => (int)u["index"]! > i))
            {
                use["index"] = (int)use["index"]! - 1;
            }

            used = [.. uses.Select(static u => (int)u["index"]!)];
            if (textures.Any(t => (int)t!["source"]! == source))
            {
                continue;
            }

            File.Delete(Path.Combine(folder, Uri.UnescapeDataString((string)images[source]!["uri"]!)));
            images.RemoveAt(source);
            foreach (var texture in textures.Where(t => (int)t!["source"]! > source))
            {
                texture!["source"] = (int)texture["source"]! - 1;
            }
        }
    }

    /// <summary>Every "...Texture" of a material, those inside its extensions included.</summary>
    private static void Collect(JsonNode? node, List<JsonObject> uses)
    {
        foreach (var (key, value) in node as JsonObject ?? [])
        {
            if (key == "extras")
            {
                continue;
            }

            if (key.EndsWith("Texture", StringComparison.Ordinal) && value is JsonObject use && use["index"] is not null)
            {
                uses.Add(use);
            }
            else
            {
                Collect(value, uses);
            }
        }
    }
}
