using System.Text.Json.Nodes;

namespace DeadlockTools.Core.Export;

/// <summary>Structural facts about an export package and what is wrong with it.</summary>
/// <param name="Problems">Failures: the package would not arrive in Blender rigged, animated and textured.</param>
/// <param name="Notes">Worth knowing, not a failure.</param>
public sealed record PackageCheck(
    int Skins,
    int Joints,
    int MeshNodes,
    int Primitives,
    IReadOnlyList<string> UnskinnedMeshes,
    int Animations,
    IReadOnlyList<string> StaticAnimations,
    int Images,
    IReadOnlyList<string> MissingImages,
    IReadOnlyList<string> MaterialsWithoutColor,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Notes)
{
    /// <summary>One skin, and every mesh node and primitive bound to it.</summary>
    public bool Rigged => Skins == 1 && Joints > 0 && UnskinnedMeshes.Count == 0;

    public bool Ok => Problems.Count == 0;
}

/// <summary>
/// Checks a package without Blender: the manifest parses, the glTF has one skin (a prop or map may have none), every mesh is skinned, every clip
/// has channels, every image file exists, and the manifest agrees with the glTF. Structural, so it
/// does not break when VRF changes how it rounds a number.
/// </summary>
public static class PackageValidator
{
    public static PackageCheck Check(string packageFolder)
    {
        var problems = new List<string>();
        var notes = new List<string>();

        PackageManifest manifest;
        try
        {
            manifest = PackageManifest.FromJson(File.ReadAllText(Path.Combine(packageFolder, PackageManifest.FileName)));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            return Failed($"manifest.json cannot be read: {e.Message}");
        }

        var gltfPath = Path.Combine(packageFolder, manifest.Gltf);
        JsonNode gltf;
        try
        {
            gltf = JsonNode.Parse(File.ReadAllText(gltfPath))!;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException)
        {
            return Failed($"{manifest.Gltf} cannot be read: {e.Message}");
        }

        var nodes = Array(gltf, "nodes");
        var meshes = Array(gltf, "meshes");
        var skins = Array(gltf, "skins");
        var accessors = Array(gltf, "accessors");
        var animations = Array(gltf, "animations");
        var images = Array(gltf, "images");
        var materials = Array(gltf, "materials");

        var joints = skins.SelectMany(static s => Array(s, "joints")).Select(static j => (int)j!).ToHashSet();
        var staticProp = manifest.Kind != AssetKind.Hero && skins.Count == 0;
        if (staticProp)
        {
            notes.Add("No skeleton: the game does not give this model one.");
        }
        else if (skins.Count != 1)
        {
            problems.Add(skins.Count == 0 ? "The glTF has no skin: nothing is rigged." : $"The glTF has {skins.Count} skins; one armature is expected.");
        }

        // Every node that draws a mesh must be skinned, and every primitive must carry joints and weights.
        var unskinned = new List<string>();
        var meshNodes = 0;
        var primitives = 0;
        foreach (var node in nodes)
        {
            if (node?["mesh"] is not { } meshIndex)
            {
                continue;
            }

            meshNodes++;
            var mesh = meshes[(int)meshIndex]!;
            var name = (string?)mesh["name"] ?? (string?)node["name"] ?? $"mesh {(int)meshIndex}";
            var meshPrimitives = Array(mesh, "primitives");
            primitives += meshPrimitives.Count;
            var unweighted = meshPrimitives.Count(static p => p?["attributes"]?["JOINTS_0"] is null || p["attributes"]?["WEIGHTS_0"] is null);

            if (!staticProp && (node["skin"] is null || unweighted > 0))
            {
                unskinned.Add(unweighted > 0 ? $"{name} ({unweighted} of {meshPrimitives.Count} primitives without skin weights)" : name);
            }
        }

        if (unskinned.Count > 0)
        {
            problems.Add($"Not rigged: {string.Join(", ", unskinned)}. These would not follow the skeleton in Blender.");
        }

        // Every clip must have channels. A clip whose channels all hold one key is a pose, which the game has too.
        var staticAnimations = new List<string>();
        foreach (var animation in animations)
        {
            var name = (string?)animation?["name"] ?? "?";
            var samplers = Array(animation, "samplers");
            var channels = Array(animation, "channels");
            var targets = channels.Select(static c => (int?)c?["target"]?["node"]).OfType<int>().ToList();
            var moving = samplers.Count(s => s?["output"] is { } output && (int?)accessors[(int)output]?["count"] > 1);

            if (channels.Count == 0)
            {
                staticAnimations.Add(name);
            }
            else if (moving == 0)
            {
                notes.Add($"{name} holds one pose (every channel has a single key).");
            }

            var offSkin = targets.Count(t => !joints.Contains(t));
            if (offSkin > 0)
            {
                notes.Add($"{name}: {offSkin} channels animate nodes outside the skin.");
            }
        }

        if (animations.Count == 0 && manifest.Kind == AssetKind.Hero)
        {
            problems.Add("The glTF has no animations.");
        }

        if (staticAnimations.Count > 0)
        {
            problems.Add($"Clips with no channels: {string.Join(", ", staticAnimations)}.");
        }

        var missingImages = images
            .Select(static i => (string?)i?["uri"])
            .OfType<string>()
            .Where(static u => !u.StartsWith("data:", StringComparison.Ordinal))
            .Where(u => !File.Exists(Path.Combine(packageFolder, Uri.UnescapeDataString(u))))
            .ToList();
        if (missingImages.Count > 0)
        {
            problems.Add($"Missing image files: {string.Join(", ", missingImages)}.");
        }

        var withoutColor = materials
            .Where(static m => m?["pbrMetallicRoughness"]?["baseColorTexture"] is null)
            .Select(static m => (string?)m?["name"] ?? "?")
            .ToList();
        if (withoutColor.Count > 0)
        {
            notes.Add($"Materials without a colour texture: {string.Join(", ", withoutColor)}.");
        }

        // Blender's glTF importer cuts animation names at 63 bytes and numbers clashes: a cut name no longer matches
        // the manifest. Mesh, node and material names keep Blender's own 255-byte limit.
        var tooLong = animations
            .Select(static x => (string?)x?["name"]).OfType<string>()
            .Where(static n => Clips.ClipNames.Bytes(n) > Clips.ClipNames.BlenderNameBytes)
            .Distinct(StringComparer.Ordinal).ToList();
        if (tooLong.Count > 0)
        {
            problems.Add($"Animation names longer than Blender's glTF importer keeps ({Clips.ClipNames.BlenderNameBytes} bytes): {string.Join(", ", tooLong.Take(5))}{(tooLong.Count > 5 ? $" and {tooLong.Count - 5} more" : "")}.");
        }

        // The manifest must describe this glTF.
        var animationNames = animations.Select(static a => (string?)a?["name"]).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var meshNames = meshes.Select(static m => (string?)m?["name"]).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var missingClips = manifest.Clips.Where(c => !animationNames.Contains(c.GltfName)).Select(static c => c.GltfName).ToList();
        if (missingClips.Count > 0)
        {
            problems.Add($"manifest.json lists clips the glTF lacks: {string.Join(", ", missingClips)}.");
        }

        var missingMeshes = manifest.Meshes.Select(static m => m.GltfName).Concat(manifest.Weapon.Parts.Concat(manifest.HeldItems).Select(static p => p.Mesh)).Where(m => !meshNames.Contains(m)).Distinct().ToList();
        if (missingMeshes.Count > 0)
        {
            problems.Add($"manifest.json names meshes the glTF lacks: {string.Join(", ", missingMeshes)}.");
        }

        if (manifest.StartClip is { } start && !animationNames.Contains(start))
        {
            problems.Add($"The start clip {start} is not in the glTF.");
        }

        return new PackageCheck(skins.Count, joints.Count, meshNodes, primitives, unskinned, animations.Count, staticAnimations,
            images.Count, missingImages, withoutColor, problems, notes);

        static PackageCheck Failed(string problem) => new(0, 0, 0, 0, [], 0, [], 0, [], [], [problem], []);
    }

    private static List<JsonNode?> Array(JsonNode? node, string key) => node?[key] is JsonArray array ? [.. array] : [];
}
