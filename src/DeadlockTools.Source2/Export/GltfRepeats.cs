using System.Numerics;
using System.Text.Json.Nodes;
using DeadlockTools.Source2.Textures;
using static DeadlockTools.Source2.Export.GltfPictures;

namespace DeadlockTools.Source2.Export;

/// <summary>Where on a texture the game looks for a place of the surface: turned and stretched, then moved (TexCoordMatrix in the shader).</summary>
internal readonly record struct TexturePlace(Vector4 Turn, Vector2 Move)
{
    public static readonly TexturePlace Same = new(new Vector4(1f, 0f, 0f, 1f), Vector2.Zero);

    /// <summary>The placing of one of the material's textures: Albedo, Normal or SelfIllum.</summary>
    public static TexturePlace Of(JsonNode game, string texture)
    {
        if (!Switch(game, "F_ENABLE_TEXTURE_TRANSFORMS"))
        {
            return Same;
        }

        var scale = Pair(game["VectorParams"]?[$"g_v{texture}TexcoordScale1"], Vector2.One);
        var offset = Pair(game["VectorParams"]?[$"g_v{texture}TexcoordOffset1"], Vector2.Zero);
        var (sin, cos) = MathF.SinCos(float.DegreesToRadians(Number(game, $"g_fl{texture}TexcoordRotation1", 0f)));
        return new TexturePlace(new Vector4(scale.X * cos, -scale.X * sin, scale.Y * sin, scale.Y * cos),
            offset + (0.5f * (Vector2.One - (scale * new Vector2(cos - sin, sin + cos)))));

        static Vector2 Pair(JsonNode? numbers, Vector2 missing) => numbers is JsonArray { Count: >= 2 } list ? new Vector2((float)list[0]!, (float)list[1]!) : missing;
    }

    public Vector2 Apply(float u, float v) => new Vector2((Turn.X * u) + (Turn.Y * v), (Turn.Z * u) + (Turn.W * v)) + Move;

    /// <summary>How often the texture fits across and down the surface.</summary>
    public Vector2 Times => new(new Vector2(Turn.X, Turn.Z).Length(), new Vector2(Turn.Y, Turn.W).Length());

    /// <summary>Whether the surface looks the same one whole step further, so one picture serves every step.</summary>
    public bool IsWhole => new[] { Turn.X, Turn.Y, Turn.Z, Turn.W }.All(static n => MathF.Abs(n - MathF.Round(n)) < 0.001f);
}

/// <summary>
/// Repeats textures as often as the game does. A material can stretch or repeat each of its textures on its own (Lady
/// Geist's fur four times across), which the glTF exporter leaves out. glTF has an extension for it, but not every program
/// reads it, and Unity's shaders have one repeat for all textures of a material: so the picture itself is repeated.
/// </summary>
internal static class GltfRepeats
{
    private const int Largest = 8192;

    /// <returns>True when the glTF changed.</returns>
    public static bool UseGameRepeats(JsonNode gltf, string folder, List<string> warnings, CancellationToken ct)
    {
        var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        GltfBuffers? buffers = null;
        foreach (var (i, name, material, game) in HeroMaterials(gltf))
        {
            ct.ThrowIfCancellationRequested();
            var (color, normal, glow) = (TexturePlace.Of(game, "Albedo"), TexturePlace.Of(game, "Normal"), TexturePlace.Of(game, "SelfIllum"));
            if (color == TexturePlace.Same && normal == TexturePlace.Same && glow == TexturePlace.Same)
            {
                continue;
            }

            try
            {
                var surface = material["pbrMetallicRoughness"];
                Use(surface?["baseColorTexture"], "color", color, color);
                Use(material["normalTexture"], "normal", normal, normal);
                Use(material["emissiveTexture"], "mask", glow, glow);
                // Roughness comes from the game's normal texture, metal (blue) from the colour texture.
                Use(surface?["metallicRoughnessTexture"], "orm", normal, color);
            }
            catch (Exception e) when (e is InvalidDataException or IOException)
            {
                warnings.Add($"The textures of material {name} do not repeat as in the game: {e.Message}");
            }

            void Use(JsonNode? slot, string kind, TexturePlace place, TexturePlace blue)
            {
                if (slot is not JsonObject use || (place == TexturePlace.Same && blue == TexturePlace.Same))
                {
                    return;
                }

                buffers ??= new GltfBuffers(gltf, folder);
                if (!(place.IsWhole && blue.IsWhole) && !IsWithinOneStep(gltf, buffers, i))
                {
                    throw new InvalidDataException("the surface is larger than one picture can show.");
                }

                var old = PictureFile(gltf, use);
                var file = $"{Path.GetFileNameWithoutExtension(name)}_repeat_{kind}_{i}.png";
                Repeat(PngPicture.Load(Path.Combine(folder, old)), place, blue)
                    .Save(Path.Combine(folder, file), hasAlpha: kind == "color" && ((string?)material["alphaMode"] ?? "OPAQUE") != "OPAQUE");
                use["index"] = AddTexture(gltf, use, file);
                replaced.Add(old);
            }
        }

        RemoveUnused(gltf, folder, replaced);
        return replaced.Count > 0;
    }

    /// <summary>The picture as the surface shows it, with as many pixels as before for each time it is shown.</summary>
    internal static PngPicture Repeat(PngPicture picture, TexturePlace place, TexturePlace blue)
    {
        var times = Vector2.Max(place.Times, blue.Times);
        var (width, height) = (Size(picture.Width, times.X), Size(picture.Height, times.Y));
        var result = new byte[width * height * 4];
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var (u, v) = ((x + 0.5f) / width, (y + 0.5f) / height);
                var (at, atBlue) = (place.Apply(u, v), blue.Apply(u, v));
                var from = picture.At(at.X, at.Y);
                var to = (y * width + x) * 4;
                picture.Rgba.AsSpan(from, 4).CopyTo(result.AsSpan(to));
                result[to + 2] = picture.Rgba[picture.At(atBlue.X, atBlue.Y) + 2];
            }
        });
        return new PngPicture(width, height, result);

        static int Size(int pixels, float times)
        {
            var size = Math.Max(1f, pixels * times);
            while (size > Largest)
            {
                size /= 2f;
            }

            return (int)MathF.Round(size);
        }
    }

    private static bool IsWithinOneStep(JsonNode gltf, GltfBuffers buffers, int material) =>
        (gltf["meshes"]?.AsArray() ?? [])
            .SelectMany(static mesh => mesh?["primitives"]?.AsArray() ?? [])
            .Where(part => (int?)part?["material"] == material && part!["attributes"]?["TEXCOORD_0"] is not null)
            .Select(static part => (int)part!["attributes"]!["TEXCOORD_0"]!)
            .Distinct()
            .All(uv => buffers.Read(uv, 2).All(static n => n is > -0.01f and < 1.01f));
}
