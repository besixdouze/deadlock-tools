using System.Text.Json;
using System.Text.Json.Serialization;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Index;
using DeadlockTools.Core.Weapons;

namespace DeadlockTools.Core.Doctor;

public enum Severity
{
    Note,
    Warning,
    Failure,
}

public sealed record DoctorProblem(FailureKind Kind, string Message);

/// <summary>What doctor found for one released hero.</summary>
/// <param name="ModelCrc">CRC32 of the compiled model in the VPK directory, to tell a moved model from a changed one.</param>
/// <param name="MissingClips">Clips the graphs reference that the game files lack.</param>
/// <param name="Package">Structural check of the test export; null when the export did not run.</param>
/// <param name="PackageFolder">Where the test export was written; not part of the baseline.</param>
public sealed record DoctorHero(
    string Id,
    string Name,
    string? Model,
    uint? ModelCrc,
    int Bones,
    int Clips,
    int Additive,
    IReadOnlyList<string> MissingClips,
    string Weapon,
    WeaponConfidence WeaponConfidence,
    string WeaponExplanation,
    int Materials,
    IReadOnlyList<string> Shaders,
    IReadOnlyList<string> MissingTextures,
    string? TestClip,
    double? ExportSeconds,
    long? ExportBytes,
    PackageCheck? Package,
    string? PackageFolder,
    IReadOnlyList<DoctorProblem> Errors)
{
    public bool Failed => Errors.Count > 0 || Package is { Ok: false };
}

public sealed record DoctorRun(
    int GameBuild,
    int? TestedBuild,
    string AppVersion,
    string Parser,
    DateTime StartedUtc,
    TimeSpan Elapsed,
    IReadOnlyList<DoctorHero> Heroes,
    IndexDiff? Index);

/// <param name="Category">Report section, e.g. "Clip counts dropped".</param>
public sealed record Finding(Severity Severity, string Category, string? HeroId, string Message);

/// <summary>
/// baselines/last-good.json: the last run that was accepted. Names, counts, paths and checksums only, never
/// game content, so it can live in the repository.
/// </summary>
public sealed record Baseline
{
    public const int CurrentSchema = 1;

    public int Schema { get; init; } = CurrentSchema;
    public required int GameBuild { get; init; }
    public required string AppVersion { get; init; }
    public required string Parser { get; init; }
    public required DateTime CreatedUtc { get; init; }

    /// <summary>Shaders the export was checked with. A shader outside this list is reported as unknown.</summary>
    public List<string> KnownShaders { get; init; } = [];

    public SortedDictionary<string, BaselineHero> Heroes { get; init; } = new(StringComparer.Ordinal);

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static Baseline FromJson(string json)
    {
        var baseline = JsonSerializer.Deserialize<Baseline>(json, JsonOptions) ?? throw new InvalidDataException("The baseline is empty.");
        return baseline.Schema == CurrentSchema ? baseline : throw new InvalidDataException($"The baseline has schema {baseline.Schema}; this version reads {CurrentSchema}.");
    }

    /// <param name="blender">The Blender check of this run; without it, measurements carry over from <paramref name="previous"/>.</param>
    public static Baseline From(DoctorRun run, IReadOnlyDictionary<string, BlenderHeroCheck>? blender = null, Baseline? previous = null) => new()
    {
        GameBuild = run.GameBuild,
        AppVersion = run.AppVersion,
        Parser = run.Parser,
        CreatedUtc = run.StartedUtc,
        KnownShaders = [.. run.Heroes.SelectMany(static h => h.Shaders).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)],
        Heroes = new SortedDictionary<string, BaselineHero>(
            run.Heroes.Where(static h => !h.Failed).ToDictionary(static h => h.Id, h =>
            {
                var check = blender?.GetValueOrDefault(h.Id);
                var old = previous?.Heroes.GetValueOrDefault(h.Id);
                return new BaselineHero(h.Name, h.Model, h.ModelCrc, h.Bones, h.Clips, [.. h.MissingClips.Order(StringComparer.Ordinal)], h.Weapon, h.WeaponConfidence)
                {
                    HeightM = blender is null ? old?.HeightM : check?.Height,
                    WeaponToHandM = blender is null ? old?.WeaponToHandM : check?.WeaponToHand,
                };
            }),
            StringComparer.Ordinal),
    };
}

public sealed record BaselineHero(
    string Name,
    string? Model,
    uint? ModelCrc,
    int Bones,
    int Clips,
    List<string> MissingClips,
    string Weapon,
    WeaponConfidence WeaponConfidence)
{
    /// <summary>Height in the start clip as Blender measured it; null when the baseline run skipped Blender.</summary>
    public double? HeightM { get; init; }

    /// <summary>Nearest weapon vertex to a hand in the start clip, as Blender measured it.</summary>
    public double? WeaponToHandM { get; init; }
}
