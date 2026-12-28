using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DeadlockTools.Core.Compatibility;

/// <summary>
/// data/overrides.json: corrections that ship without an app release, and the game build this data was tested
/// against. Data only, never code or paths outside the game; <see cref="Validate"/> enforces that.
/// Schema: schemas/overrides.schema.json.
/// </summary>
public sealed partial record OverridesFile
{
    public const int CurrentSchema = 1;

    /// <summary>Largest file the app accepts, downloaded or not.</summary>
    public const int MaxBytes = 256 * 1024;

    [JsonPropertyName("schema")] public int Schema { get; init; } = CurrentSchema;

    /// <summary>Raised on every published change. The app keeps the highest valid revision it has seen.</summary>
    [JsonPropertyName("revision")] public int Revision { get; init; }

    /// <summary>The Deadlock compatibility version: the game build the app and this data were tested against.</summary>
    [JsonPropertyName("last_tested_build")] public int LastTestedBuild { get; init; }

    [JsonPropertyName("heroes")] public Dictionary<string, HeroOverride> Heroes { get; init; } = [];

    public HeroOverride? For(string heroId) => Heroes.GetValueOrDefault(heroId);

    /// <summary>Parses and validates. Throws <see cref="InvalidDataException"/> with every problem found.</summary>
    public static OverridesFile Parse(string json)
    {
        if (json.Length > MaxBytes)
        {
            throw new InvalidDataException($"overrides.json is larger than {MaxBytes / 1024} KB.");
        }

        OverridesFile? file;
        try
        {
            file = JsonSerializer.Deserialize<OverridesFile>(json);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"overrides.json is not valid JSON: {e.Message}", e);
        }

        if (file is null)
        {
            throw new InvalidDataException("overrides.json is empty.");
        }

        var problems = file.Validate();
        return problems.Count == 0 ? file : throw new InvalidDataException("overrides.json is not valid: " + string.Join(" ", problems));
    }

    public static OverridesFile Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>The copy bundled next to the executable, in data/overrides.json.</summary>
    public static string BundledPath => Path.Combine(AppContext.BaseDirectory, "data", "overrides.json");

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>Every rule the file breaks; empty when it is usable.</summary>
    public List<string> Validate()
    {
        var problems = new List<string>();
        if (Schema != CurrentSchema)
        {
            problems.Add($"It has schema {Schema}; this version reads schema {CurrentSchema}.");
        }

        if (LastTestedBuild <= 0)
        {
            problems.Add("last_tested_build must be a game build number.");
        }

        if (Revision < 0)
        {
            problems.Add("revision must not be negative.");
        }

        foreach (var (id, hero) in Heroes)
        {
            if (!HeroId().IsMatch(id))
            {
                problems.Add($"\"{id}\" is not a hero record ID like hero_haze.");
            }

            if (hero is null)
            {
                problems.Add($"{id} is null.");
                continue;
            }

            if (hero.DisplayName is { } name && (name.Length is 0 or > 64 || name.Any(char.IsControl)))
            {
                problems.Add($"{id}.display_name must be 1 to 64 printable characters.");
            }

            foreach (var part in hero.WeaponMeshes ?? [])
            {
                if (!WeaponPartText().IsMatch(part ?? ""))
                {
                    problems.Add($"{id}.weapon_meshes has \"{part}\"; use a mesh name or mesh:material.");
                }
            }

            foreach (var part in hero.HeldItems ?? [])
            {
                if (!WeaponPartText().IsMatch(part ?? ""))
                {
                    problems.Add($"{id}.held_items has \"{part}\"; use a mesh name or mesh:material.");
                }
            }

            if (hero.DefaultClip is { } clip && !IsGamePathOrName(clip))
            {
                problems.Add($"{id}.default_clip \"{clip}\" must be a clip name or a path inside the game files.");
            }

            if (hero.Notes.Length > 2000 || hero.Notes.Any(static c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t'))
            {
                problems.Add($"{id}.notes must be under 2000 printable characters.");
            }
        }

        return problems;
    }

    /// <summary>A relative game path or name: lower-case path characters, no "..", no drive, no leading slash.</summary>
    public static bool IsGamePathOrName(string text) =>
        GamePath().IsMatch(text) && !text.Contains("..", StringComparison.Ordinal) && !text.StartsWith('/');

    [GeneratedRegex("^hero_[a-z0-9_]+$")]
    private static partial Regex HeroId();

    [GeneratedRegex(@"^[A-Za-z0-9_.\- ]{1,128}(:[A-Za-z0-9_.\- ]{1,128})?$")]
    private static partial Regex WeaponPartText();

    [GeneratedRegex(@"^[A-Za-z0-9_./+\-]{1,260}$")]
    private static partial Regex GamePath();
}

public sealed record HeroOverride
{
    [JsonPropertyName("display_name")] public string? DisplayName { get; init; }
    [JsonPropertyName("hidden")] public bool Hidden { get; init; }

    /// <summary>
    /// Weapon parts as <c>mesh</c> or <c>mesh:material</c>. Null: detect. Empty: the hero has no weapon mesh
    /// (confirmed by hand), so detection stops warning about it.
    /// </summary>
    [JsonPropertyName("weapon_meshes")] public List<string>? WeaponMeshes { get; init; }

    /// <summary>What the hero carries besides the weapon, spelled as <see cref="WeaponMeshes"/>. Null: detect. Empty: nothing.</summary>
    [JsonPropertyName("held_items")] public List<string>? HeldItems { get; init; }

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
