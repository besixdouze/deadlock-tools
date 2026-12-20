using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeadlockTools.Core.Compatibility;

/// <summary>
/// data/overrides.json: corrections that ship without an app release, and the game build this data was tested
/// against. Data only, never code or paths outside the game.
/// </summary>
public sealed record OverridesFile
{
    public const int CurrentSchema = 1;

    [JsonPropertyName("schema")] public int Schema { get; init; } = CurrentSchema;

    /// <summary>The Deadlock compatibility version: the game build the app and this data were tested against.</summary>
    [JsonPropertyName("last_tested_build")] public int LastTestedBuild { get; init; }

    [JsonPropertyName("heroes")] public Dictionary<string, HeroOverride> Heroes { get; init; } = [];

    public HeroOverride? For(string heroId) => Heroes.GetValueOrDefault(heroId);

    public static OverridesFile Parse(string json)
    {
        var file = JsonSerializer.Deserialize<OverridesFile>(json)
            ?? throw new InvalidDataException("overrides.json is empty.");

        if (file.Schema != CurrentSchema)
        {
            throw new InvalidDataException($"overrides.json has schema {file.Schema}; this version reads schema {CurrentSchema}.");
        }

        return file;
    }

    public static OverridesFile Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>The copy bundled next to the executable, in data/overrides.json.</summary>
    public static string BundledPath => Path.Combine(AppContext.BaseDirectory, "data", "overrides.json");
}

public sealed record HeroOverride
{
    [JsonPropertyName("display_name")] public string? DisplayName { get; init; }
    [JsonPropertyName("hidden")] public bool Hidden { get; init; }
    [JsonPropertyName("weapon_meshes")] public List<string>? WeaponMeshes { get; init; }
    [JsonPropertyName("default_clip")] public string? DefaultClip { get; init; }
    [JsonPropertyName("notes")] public string Notes { get; init; } = "";
}

public enum BuildStatus
{
    /// <summary>The installed build is the one the data was tested against.</summary>
    Tested,
    /// <summary>The game is newer; things may have moved. Run doctor.</summary>
    Newer,
    /// <summary>The game is older than the tested build.</summary>
    Older,
}

public static class Compatibility
{
    public static BuildStatus Compare(int installedBuild, int testedBuild) =>
        installedBuild == testedBuild ? BuildStatus.Tested
        : installedBuild > testedBuild ? BuildStatus.Newer
        : BuildStatus.Older;

    public static string Describe(int installedBuild, int testedBuild) => Compare(installedBuild, testedBuild) switch
    {
        BuildStatus.Tested => $"Tested against this build ({testedBuild}).",
        BuildStatus.Newer => $"Build {installedBuild} is newer than the tested build {testedBuild}. Run doctor before trusting exports.",
        _ => $"Build {installedBuild} is older than the tested build {testedBuild}. Update the game in Steam.",
    };
}
