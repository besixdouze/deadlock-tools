using System.Numerics;
using System.Text.Json.Nodes;

namespace DeadlockTools.Source2.Export;

/// <summary>Swaps the pictures of a glTF's materials: what <see cref="GltfColors"/>, <see cref="GltfGlow"/> and <see cref="GltfSeeThrough"/> share.</summary>
internal static class GltfPictures
{
    /// <summary>The materials that use the game's hero shader, with their place in the list and the game's own values.</summary>
    public static IEnumerable<(int Index, string Name, JsonNode Material, JsonNode Game)> HeroMaterials(JsonNode gltf)
    {
        var materials = gltf["materials"]?.AsArray() ?? [];
        for (var i = 0; i < materials.Count; i++)
        {
            if (materials[i] is { } material && material["extras"]?["vmat"] is { } game && (string?)game["ShaderName"] == "pbr.vfx")
            {
                yield return (i, (string?)material["name"] ?? $"material_{i}", material, game);
            }
        }
    }

    public static bool Switch(JsonNode game, string name, bool missing = false) => (int?)game["IntParams"]?[name] is { } value ? value != 0 : missing;

    public static float Number(JsonNode game, string name, float missing) => (float?)game["FloatParams"]?[name] ?? missing;

    public static string? Texture(JsonNode game, string name) => (string?)game["TextureParams"]?[name];

    /// <summary>The file a material's texture shows, relative to the package.</summary>
    public static string PictureFile(JsonNode gltf, JsonNode use)
    {
        var image = gltf["images"]![(int)gltf["textures"]![(int)use["index"]!]!["source"]!]!;
        return Uri.UnescapeDataString((string?)image["uri"] ?? throw new InvalidDataException("its picture is not a file."));
    }

    public static Vector3 Vector(JsonNode? numbers, Vector3 missing) =>
        numbers is JsonArray { Count: >= 3 } list ? new Vector3((float)list[0]!, (float)list[1]!, (float)list[2]!) : missing;

    /// <summary>A texture for the new file, sampled like the one it replaces.</summary>
    public static int AddTexture(JsonNode gltf, JsonNode old, string file)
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
    /// Deletes those of the pictures no material uses any more, and takes them out of the lists. Everything behind them moves up, so
    /// the numbers that point into the lists change too.
    /// </summary>
    public static void RemoveUnused(JsonNode gltf, string folder, HashSet<string> files)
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
