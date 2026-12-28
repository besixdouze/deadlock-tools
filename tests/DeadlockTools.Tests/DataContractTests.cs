using System.Text.Json;
using System.Text.Json.Nodes;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Weapons;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class ManifestTests
{
    internal static PackageManifest Sample() => new()
    {
        AppVersion = "0.1.0",
        GameBuild = 6916,
        TestedBuild = 6916,
        Parser = "ValveResourceFormat 21.2.7894",
        Hero = new ManifestHero("hero_example", "Example", "models/heroes/example/example.vmdl"),
        Gltf = "example.gltf",
        StartClip = "models/heroes/example/clips/stand_idle",
        StartPose = StartPose.Rest,
        RestPoseWeapon = RestPoseWeapon.Hidden,
        Clips =
        [
            new ManifestClip("models/heroes/example/clips/stand_idle", "Example | stand_idle",
                "models/heroes/example/clips/stand_idle.vnmclip", 30, 56, 1.8333f, false, "Idle", true),
        ],
        Weapon = new ManifestWeapon(["example.gun"], [new ManifestWeaponPart("example.gun", null), new ManifestWeaponPart("example.body", "example_gun")], ["weapon"], WeaponConfidence.High, "100 % on weapon bones.", []),
        HeldItems = [new ManifestWeaponPart("example.book", null), new ManifestWeaponPart("example.body", "example_bag")],
        Meshes = [new ManifestMesh("example.gun", "gun", true, true)],
        Materials = [new ManifestMaterial("example", "models/heroes/example/materials/example.vmat", "pbr.vfx",
            new Dictionary<string, string> { ["g_tTintMaskRimLightMask"] = "extra_textures/example_tint_rim_mask.png" })],
        Warnings = ["a warning"],
    };

    [Test]
    public void RoundTripKeepsEverything()
    {
        var json = Sample().ToJson();
        var again = PackageManifest.FromJson(json).ToJson();
        Assert.That(again, Is.EqualTo(json));
    }

    [Test]
    public void KeysAreSnakeCase()
    {
        var json = JsonNode.Parse(Sample().ToJson())!;
        Assert.That(json["game_build"]!.GetValue<int>(), Is.EqualTo(6916));
        Assert.That(json["start_clip"], Is.Not.Null);
        Assert.That(json["clips"]![0]!["gltf_name"], Is.Not.Null);
        Assert.That(json["weapon"]!["confidence"]!.GetValue<string>(), Is.EqualTo("high"));
    }

    [Test]
    public void OtherSchemaIsRejected()
    {
        var json = JsonNode.Parse(Sample().ToJson())!;
        json["schema"] = 99;
        Assert.Throws<InvalidDataException>(() => PackageManifest.FromJson(json.ToJsonString()));
    }

    /// <summary>The JSON schema and the C# record must describe the same fields.</summary>
    [Test]
    public void SchemaFileMatchesTheRecord()
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(ArchitectureTests.RepoRoot(), "schemas", "manifest.schema.json")))!;
        var sample = JsonNode.Parse(Sample().ToJson())!.AsObject();

        CheckObject(schema, sample, "$");
    }

    private static void CheckObject(JsonNode schema, JsonObject value, string where)
    {
        var properties = schema["properties"]!.AsObject();
        var required = schema["required"]?.AsArray().Select(static n => n!.GetValue<string>()).ToHashSet() ?? [];

        Assert.That(value.Select(static kv => kv.Key), Is.EquivalentTo(properties.Select(static kv => kv.Key)), $"properties of {where}");
        Assert.That(required, Is.SubsetOf(value.Select(static kv => kv.Key)), $"required of {where}");

        foreach (var (key, child) in value)
        {
            var childSchema = properties[key]!;
            if (child is JsonObject obj && childSchema["properties"] is not null)
            {
                CheckObject(childSchema, obj, $"{where}.{key}");
            }
            else if (child is JsonArray { Count: > 0 } array && array[0] is JsonObject first && childSchema["items"]?["properties"] is not null)
            {
                CheckObject(childSchema["items"]!, first, $"{where}.{key}[0]");
            }
        }
    }
}

public class OverridesTests
{
    [Test]
    public void ParsesTheSpecExample()
    {
        const string json = """
            { "schema": 1, "last_tested_build": 6916,
              "heroes": { "hero_example": { "display_name": null, "hidden": false, "weapon_meshes": null, "default_clip": null, "notes": "" } } }
            """;
        var file = OverridesFile.Parse(json);

        Assert.That(file.LastTestedBuild, Is.EqualTo(6916));
        Assert.That(file.For("hero_example"), Is.Not.Null);
        Assert.That(file.For("hero_missing"), Is.Null);
    }

    [Test]
    public void OtherSchemaIsRejected() =>
        Assert.Throws<InvalidDataException>(() => OverridesFile.Parse("""{ "schema": 2, "last_tested_build": 1, "heroes": {} }"""));

    [Test]
    public void BundledFileIsValid()
    {
        var file = OverridesFile.Load(Path.Combine(ArchitectureTests.RepoRoot(), "data", "overrides.json"));
        Assert.That(file.LastTestedBuild, Is.GreaterThan(0));
    }

    [TestCase(6916, 6916, BuildStatus.Tested)]
    [TestCase(6920, 6916, BuildStatus.Newer)]
    [TestCase(6900, 6916, BuildStatus.Older)]
    public void ComparesBuilds(int installed, int tested, BuildStatus expected) =>
        Assert.That(Compatibility.Compare(installed, tested), Is.EqualTo(expected));
}

public class GameRulesTests
{
    [Test]
    public void ReadsClientVersionFromSteamInf()
    {
        var values = SteamInf.Parse("ClientVersion=6916\r\nServerVersion=6916\nProductName=citadel\nappID=1422450\n");
        Assert.That(SteamInf.ReadBuild(values), Is.EqualTo(6916));
        Assert.That(values["productname"], Is.EqualTo("citadel"));
    }

    [Test]
    public void MissingClientVersionIsNull() =>
        Assert.That(SteamInf.ReadBuild(SteamInf.Parse("ProductName=citadel")), Is.Null);

    [TestCase("EHeroDevState_Release", false, false, true)]
    [TestCase("EHeroDevState_Release", true, false, false)]
    [TestCase("EHeroDevState_Release", false, true, false)]
    [TestCase("EHeroDevState_InDevelopment", false, false, false)]
    [TestCase(null, false, false, false)]
    public void ReleasedHeroRule(string? state, bool disabled, bool inDevelopment, bool released) =>
        Assert.That(HeroRules.IsReleased(state, disabled, inDevelopment), Is.EqualTo(released));

    [Test]
    public void FolderNamesAreSafe()
    {
        Assert.That(DeadlockTools.Source2.Export.GltfPackageExporter.SafeFileName("Mo & Krill"), Is.EqualTo("Mo_Krill"));
        Assert.That(DeadlockTools.Source2.Export.GltfPackageExporter.SafeFileName("The Doorman"), Is.EqualTo("The_Doorman"));
        Assert.That(DeadlockTools.Source2.Export.GltfPackageExporter.SafeFileName("a/b:c"), Is.EqualTo("a_b_c"));
    }

    [Test]
    public void ErrorJsonDoesNotThrowOnUnknownFields()
    {
        // Newer data files may add fields; older apps must still read them.
        var file = OverridesFile.Parse("""{ "schema": 1, "last_tested_build": 1, "heroes": {}, "future": true }""");
        Assert.That(file.LastTestedBuild, Is.EqualTo(1));
        Assert.That(JsonSerializer.Serialize(file), Does.Contain("last_tested_build"));
    }
}
