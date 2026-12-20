using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeadlockTools.Core.Export;

/// <summary>
/// manifest.json, the contract between the app and the Blender add-on. Bump <see cref="CurrentSchema"/> on any
/// breaking change and update schemas/manifest.schema.json with it.
/// </summary>
public sealed record PackageManifest
{
    public const int CurrentSchema = 1;
    public const string FileName = "manifest.json";

    public int Schema { get; init; } = CurrentSchema;
    public required string AppVersion { get; init; }
    public required int GameBuild { get; init; }

    /// <summary>The game build the app was tested against when it wrote this package.</summary>
    public int? TestedBuild { get; init; }

    /// <summary>The parser library and version, e.g. "ValveResourceFormat 21.2.7894".</summary>
    public string? Parser { get; init; }

    public required ManifestHero Hero { get; init; }

    /// <summary>The glTF file name, relative to the manifest.</summary>
    public required string Gltf { get; init; }

    /// <summary>gltf_name of the clip to play after import. Null when no clip was exported.</summary>
    public string? StartClip { get; init; }

    public List<ManifestClip> Clips { get; init; } = [];
    public required ManifestWeapon Weapon { get; init; }
    public List<ManifestMesh> Meshes { get; init; } = [];
    public List<ManifestMaterial> Materials { get; init; } = [];
    public List<string> Warnings { get; init; } = [];

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static PackageManifest FromJson(string json)
    {
        var manifest = JsonSerializer.Deserialize<PackageManifest>(json, JsonOptions)
            ?? throw new InvalidDataException("manifest.json is empty.");

        return manifest.Schema == CurrentSchema
            ? manifest
            : throw new InvalidDataException($"manifest.json has schema {manifest.Schema}; this version reads schema {CurrentSchema}.");
    }
}

public sealed record ManifestHero(string Id, string Name, string Model);

/// <param name="GltfName">Animation name inside the glTF: the clip path without its final extension.</param>
/// <param name="ActionName">Readable name for the Blender action, e.g. "Haze | weapon_stand_idle".</param>
/// <param name="Frames">Frame samples. The clip spans Frames - 1 intervals, so at 30 fps Blender shows Frames - 1 frames of length.</param>
/// <param name="Duration">Seconds.</param>
public sealed record ManifestClip(string GltfName, string ActionName, string Path, float Fps, int Frames, float Duration, bool Additive, string Group);

/// <param name="Meshes">glTF mesh names that hold the weapon, wholly or in part.</param>
/// <param name="Parts">The weapon pieces: a whole mesh, or the primitives of one material inside a mesh.</param>
public sealed record ManifestWeapon(List<string> Meshes, List<ManifestWeaponPart> Parts, List<string> Bones, Weapons.WeaponConfidence Confidence, string Explanation, List<string> RelatedModels);

/// <param name="Mesh">glTF mesh name.</param>
/// <param name="Material">glTF material name of the weapon primitives, or null when the whole mesh is the weapon.</param>
public sealed record ManifestWeaponPart(string Mesh, string? Material);

/// <param name="GltfName">Mesh name in the glTF, e.g. "haze.haze_gun_l".</param>
/// <param name="IsWeapon">True when the whole mesh is the weapon; a mesh with only some weapon primitives is in weapon.parts.</param>
public sealed record ManifestMesh(string GltfName, string SourceName, bool VisibleByDefault, bool IsWeapon);

/// <param name="Name">Material name in the glTF.</param>
/// <param name="ExtraTextures">Texture parameter to PNG path relative to the manifest, for inputs glTF has no slot for.</param>
public sealed record ManifestMaterial(string Name, string Path, string Shader, Dictionary<string, string> ExtraTextures);
