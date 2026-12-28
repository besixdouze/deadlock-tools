using System.Text.Json.Nodes;
using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Doctor;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Weapons;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class BlenderNameTests
{
    [Test]
    public void ShortNamesAreKept()
    {
        var names = ClipNames.FitForBlender(["models/heroes_staging/haze/clips/weapon_stand_idle"]);
        Assert.That(names.Single().Value, Is.EqualTo("models/heroes_staging/haze/clips/weapon_stand_idle"));
    }

    [Test]
    public void LongPathsLoseLeadingFoldersAndStayUnique()
    {
        const string folder = "models/heroes_staging/magician_v2/dmx/animation/ag2/";
        var long1 = folder + "weapon_stand_idle";
        var long2 = folder + "weapon_stand_idle_turn_left";
        var names = ClipNames.FitForBlender([long1, long2]);

        Assert.That(names[long1], Is.EqualTo("heroes_staging/magician_v2/dmx/animation/ag2/weapon_stand_idle"));
        Assert.That(names[long2], Is.EqualTo("magician_v2/dmx/animation/ag2/weapon_stand_idle_turn_left"));
        Assert.That(names.Values.Select(ClipNames.Bytes), Has.All.LessThanOrEqualTo(ClipNames.BlenderNameBytes));
        Assert.That(names.Values.Distinct().Count(), Is.EqualTo(2));
    }

    [Test]
    public void ClashesAndOverlongLeavesGetAHash()
    {
        var a = "models/a/" + new string('x', 70);
        var b = "models/b/" + new string('x', 70);
        var shortClash = "x/clips/idle";
        var longClash = new string('p', 60) + "/x/clips/idle";
        var names = ClipNames.FitForBlender([a, b, shortClash, longClash]);

        Assert.That(names[a], Does.Match("^x+~[0-9a-f]{8}$"));
        Assert.That(names[a], Is.Not.EqualTo(names[b]));
        Assert.That(names[shortClash], Is.EqualTo(shortClash), "a name that fits is never renamed");
        Assert.That(names[longClash], Does.EndWith(names[longClash][^9..]).And.Not.EqualTo(shortClash));
        Assert.That(names.Values.Select(ClipNames.Bytes), Has.All.LessThanOrEqualTo(ClipNames.BlenderNameBytes));
        Assert.That(ClipNames.FitForBlender([a])[a], Is.EqualTo(names[a]), "deterministic");
    }

    [Test]
    public void ReadableNamesAreCutNotSplit()
    {
        var name = "Deadman Danny | " + new string('y', 60);
        var fitted = ClipNames.FitForBlender([name], dropFolders: false)[name];
        Assert.That(fitted, Does.StartWith("Deadman Danny | y"));
        Assert.That(ClipNames.Bytes(fitted), Is.EqualTo(ClipNames.BlenderNameBytes));
    }
}

public class StartClipTests
{
    private static ClipInfo Clip(string leaf, int frames = 30, bool additive = false, bool loaded = true) =>
        new($"models/heroes/x/clips/{leaf}.vnmclip", frames, 30, frames / 30f, additive, "x", loaded);

    [Test]
    public void PrefersTheWeaponStandIdle()
    {
        var clips = new[] { Clip("sleep_idle"), Clip("shopping_idle"), Clip("weapon_crouch_idle"), Clip("weapon_stand_idle"), Clip("item_stand_idle"), Clip("run_n") };
        Assert.That(StartClip.Choose(clips, null)!.Name, Is.EqualTo("weapon_stand_idle"));
    }

    [Test]
    public void SkipsSingleFramePosesAndAdditiveClips()
    {
        var clips = new[] { Clip("weapon_stand_idle", frames: 1), Clip("aim_weapon_stand_idle", additive: true), Clip("out_of_combat_idle") };
        Assert.That(StartClip.Choose(clips, null)!.Name, Is.EqualTo("out_of_combat_idle"));
    }

    [Test]
    public void SimplestNameWithoutPreferredTokens()
    {
        var clips = new[] { Clip("hideout_crouch_idle"), Clip("idle"), Clip("sleep_idle") };
        Assert.That(StartClip.Choose(clips, null)!.Name, Is.EqualTo("idle"));
    }

    [Test]
    public void OverrideWinsByLeafOrPath()
    {
        var clips = new[] { Clip("weapon_stand_idle"), Clip("sleep_idle") };
        Assert.That(StartClip.Choose(clips, "sleep_idle")!.Name, Is.EqualTo("sleep_idle"));
        Assert.That(StartClip.Choose(clips, "models/heroes/x/clips/sleep_idle.vnmclip")!.Name, Is.EqualTo("sleep_idle"));
        Assert.That(StartClip.Choose(clips, "no_such_clip")!.Name, Is.EqualTo("weapon_stand_idle"));
    }

    [Test]
    public void FallsBackOutsideIdleAndIgnoresUnloaded()
    {
        Assert.That(StartClip.Choose([Clip("weapon_stand_idle", loaded: false), Clip("run_n")], null)!.Name, Is.EqualTo("run_n"));
        Assert.That(StartClip.Choose([], null), Is.Null);
    }
}

public class PackageValidatorTests
{
    private string folder = "";

    [SetUp]
    public void Write()
    {
        folder = Path.Combine(Path.GetTempPath(), $"dt-package-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, PackageManifest.FileName), ManifestTests.Sample().ToJson());
        File.WriteAllText(Path.Combine(folder, "example_color.png"), "png");
        SaveGltf(Gltf());
    }

    [TearDown]
    public void Delete() => Directory.Delete(folder, recursive: true);

    /// <summary>Three skinned meshes on one skin, one moving clip, one image: what a good package looks like.</summary>
    private static JsonObject Gltf() => JsonNode.Parse("""
        {
          "nodes": [
            { "name": "root", "children": [1] }, { "name": "spine" },
            { "name": "gun", "mesh": 0, "skin": 0 }, { "name": "body", "mesh": 1, "skin": 0 },
            { "name": "book", "mesh": 2, "skin": 0 }
          ],
          "skins": [ { "joints": [0, 1] } ],
          "meshes": [
            { "name": "example.gun", "primitives": [ { "attributes": { "POSITION": 0, "JOINTS_0": 1, "WEIGHTS_0": 2 } } ] },
            { "name": "example.body", "primitives": [ { "attributes": { "POSITION": 0, "JOINTS_0": 1, "WEIGHTS_0": 2 } } ] },
            { "name": "example.book", "primitives": [ { "attributes": { "POSITION": 0, "JOINTS_0": 1, "WEIGHTS_0": 2 } } ] }
          ],
          "accessors": [ { "count": 3 }, { "count": 3 }, { "count": 3 }, { "count": 56 }, { "count": 56 }, { "count": 1 } ],
          "animations": [ {
            "name": "models/heroes/example/clips/stand_idle",
            "samplers": [ { "input": 3, "output": 4 } ],
            "channels": [ { "sampler": 0, "target": { "node": 1, "path": "rotation" } } ]
          } ],
          "materials": [ { "name": "example", "pbrMetallicRoughness": { "baseColorTexture": { "index": 0 } } } ],
          "images": [ { "uri": "example_color.png" } ]
        }
        """)!.AsObject();

    private void SaveGltf(JsonNode gltf) => File.WriteAllText(Path.Combine(folder, "example.gltf"), gltf.ToJsonString());

    [Test]
    public void GoodPackagePasses()
    {
        var check = PackageValidator.Check(folder);
        Assert.That(check.Problems, Is.Empty);
        Assert.That(check.Rigged, Is.True);
        Assert.That(check.Joints, Is.EqualTo(2));
        Assert.That(check.Animations, Is.EqualTo(1));
    }

    [Test]
    public void MeshWithoutSkinIsNotRigged()
    {
        var gltf = Gltf();
        gltf["nodes"]![2]!.AsObject().Remove("skin");
        gltf["meshes"]![1]!["primitives"]![0]!["attributes"]!.AsObject().Remove("WEIGHTS_0");
        SaveGltf(gltf);

        var check = PackageValidator.Check(folder);
        Assert.That(check.Rigged, Is.False);
        Assert.That(check.UnskinnedMeshes, Is.EqualTo(new[] { "example.gun", "example.body (1 of 1 primitives without skin weights)" }));
    }

    [Test]
    public void NoSkinFails()
    {
        var gltf = Gltf();
        gltf.Remove("skins");
        SaveGltf(gltf);
        Assert.That(PackageValidator.Check(folder).Problems, Has.Some.Contains("no skin"));
    }

    [Test]
    public void AnimationWithoutChannelsFailsButAHeldPoseIsANote()
    {
        var gltf = Gltf();
        gltf["animations"]![0]!["samplers"]![0]!["output"] = 5;
        SaveGltf(gltf);
        var pose = PackageValidator.Check(folder);
        Assert.That(pose.Problems, Is.Empty);
        Assert.That(pose.Notes, Has.Some.Contains("holds one pose"));

        gltf["animations"]![0]!["channels"] = new JsonArray();
        SaveGltf(gltf);
        Assert.That(PackageValidator.Check(folder).Problems, Has.Some.Contains("no channels"));
    }

    [Test]
    public void MissingImageAndManifestMismatchFail()
    {
        File.Delete(Path.Combine(folder, "example_color.png"));
        var gltf = Gltf();
        gltf["meshes"]![1]!["name"] = "renamed";
        gltf["meshes"]![2]!["name"] = "renamed too";
        gltf["animations"]![0]!["name"] = "other";
        SaveGltf(gltf);

        var problems = PackageValidator.Check(folder).Problems;
        Assert.That(problems, Has.Some.Contains("Missing image files: example_color.png"));
        Assert.That(problems, Has.Some.Contains("meshes the glTF lacks: example.body, example.book"));
        Assert.That(problems, Has.Some.Contains("clips the glTF lacks"));
        Assert.That(problems, Has.Some.Contains("start clip"));
    }

    [Test]
    public void AnimationNamesTheImporterWouldCutFail()
    {
        var gltf = Gltf();
        gltf["nodes"]![1]!["name"] = new string('n', 64);
        SaveGltf(gltf);
        Assert.That(PackageValidator.Check(folder).Problems, Is.Empty, "Blender keeps 255 bytes of a node name");

        gltf["animations"]![0]!["name"] = new string('a', 64);
        SaveGltf(gltf);
        Assert.That(PackageValidator.Check(folder).Problems, Has.Some.Contains("longer than Blender's glTF importer keeps"));
    }

    [Test]
    public void UnreadableManifestFails() =>
        Assert.That(PackageValidator.Check(Path.Combine(folder, "missing")).Problems.Single(), Does.Contain("manifest.json cannot be read"));
}

public class BaselineComparerTests
{
    private static readonly PackageCheck GoodPackage = new(1, 100, 2, 3, [], 1, [], 4, [], [], [], []);

    private static DoctorHero Hero(string id, string name, int clips = 100, string weapon = "gun", WeaponConfidence confidence = WeaponConfidence.High,
        string model = "models/x.vmdl", uint crc = 1, IReadOnlyList<string>? missingClips = null, IReadOnlyList<string>? shaders = null,
        IReadOnlyList<DoctorProblem>? errors = null, PackageCheck? package = null) =>
        new(id, name, model, crc, 100, clips, 10, missingClips ?? [], weapon, confidence, "because", 3, shaders ?? ["pbr.vfx"], [],
            "x/weapon_stand_idle", 1.0, 1000, package ?? GoodPackage, null, errors ?? []);

    private static DoctorRun Run(params DoctorHero[] heroes) =>
        new(6920, 6916, "0.1.0", "ValveResourceFormat 21.2.7894", new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(2), heroes, null);

    private static Baseline BaselineOf(params DoctorHero[] heroes) => Baseline.From(Run(heroes)) with { GameBuild = 6916 };

    [Test]
    public void SameRunIsCleanApartFromTheBuild()
    {
        var hero = Hero("hero_a", "A");
        var findings = BaselineComparer.Compare(BaselineOf(hero), Run(hero) with { GameBuild = 6916 });
        Assert.That(findings, Is.Empty);
        Assert.That(BaselineComparer.ExitCode(findings), Is.EqualTo(0));
    }

    [Test]
    public void ReportsEveryChecklistCategory()
    {
        var before = BaselineOf(
            Hero("hero_a", "A"), Hero("hero_b", "B", clips: 100), Hero("hero_c", "C"), Hero("hero_gone", "Gone"), Hero("hero_e", "E", model: "models/old.vmdl"));
        var after = Run(
            Hero("hero_a", "A", crc: 2),
            Hero("hero_b", "B", clips: 89, missingClips: ["x/new_missing.vnmclip"]),
            Hero("hero_c", "C", weapon: "", confidence: WeaponConfidence.NotFound, shaders: ["pbr.vfx", "new_shader.vfx"]),
            Hero("hero_e", "E", model: "models/new.vmdl"),
            Hero("hero_new", "New"));

        var findings = BaselineComparer.Compare(before, after);
        var categories = findings.Select(static f => f.Category).ToList();

        Assert.That(categories, Is.SupersetOf(new[]
        {
            "Game build", "Heroes added", "Heroes removed", "Models moved", "Models changed", "Clip counts dropped", "Missing clips",
            "Weapon confidence lost", "Weapon not found", "Unknown shaders",
        }));
        Assert.That(findings.Single(static f => f.Category == "Clip counts dropped").Message, Does.Contain("100 -> 89"));
        Assert.That(findings.Single(static f => f.Category == "Unknown shaders").Message, Does.StartWith("new_shader.vfx, used by C"));
        Assert.That(BaselineComparer.ExitCode(findings), Is.EqualTo(1));
    }

    [Test]
    public void TenPercentDropIsNotReported()
    {
        var findings = BaselineComparer.Compare(BaselineOf(Hero("hero_a", "A", clips: 100)), Run(Hero("hero_a", "A", clips: 90)) with { GameBuild = 6916 });
        Assert.That(findings.Select(static f => f.Category), Has.None.EqualTo("Clip counts dropped"));
    }

    [Test]
    public void MediumToHighIsNotALoss()
    {
        var findings = BaselineComparer.Compare(BaselineOf(Hero("hero_a", "A", confidence: WeaponConfidence.Medium)),
            Run(Hero("hero_a", "A", confidence: WeaponConfidence.High)) with { GameBuild = 6916 });
        Assert.That(findings, Is.Empty);
    }

    [Test]
    public void ErrorsAndBrokenPackagesAreFailures()
    {
        var broken = new PackageCheck(0, 0, 1, 1, ["body"], 1, [], 1, [], [], ["The glTF has no skin: nothing is rigged."], []);
        var findings = BaselineComparer.Compare(null, Run(
            Hero("hero_a", "A", errors: [new DoctorProblem(FailureKind.UnsupportedFormat, "vmdl v99")]),
            Hero("hero_b", "B", package: broken)));

        var failures = findings.Where(static f => f.Severity == Severity.Failure).Select(static f => f.Message).ToList();
        Assert.That(failures, Has.Some.Contains(FailureKinds.Describe(FailureKind.UnsupportedFormat)));
        Assert.That(failures, Has.Some.Contains("nothing is rigged"));
        Assert.That(BaselineComparer.ExitCode(findings), Is.EqualTo(2));
    }

    [Test]
    public void ConfirmedNoWeaponIsNotAWarning()
    {
        var overrides = Core.Compatibility.OverridesFile.Parse("""{ "schema": 1, "last_tested_build": 6916, "heroes": { "hero_a": { "weapon_meshes": [] } } }""");
        var hero = Hero("hero_a", "A", weapon: "", confidence: WeaponConfidence.NotFound);
        var findings = BaselineComparer.Compare(BaselineOf(hero), Run(hero) with { GameBuild = 6916 }, overrides);
        Assert.That(findings, Is.Empty);
    }

    [Test]
    public void BaselineHoldsNamesCountsAndChecksumsOnly()
    {
        var baseline = BaselineOf(Hero("hero_a", "A"), Hero("hero_bad", "Bad", errors: [new DoctorProblem(FailureKind.CorruptedResource, "x")]));
        var json = JsonNode.Parse(baseline.ToJson())!;

        Assert.That(json["heroes"]!.AsObject().Select(static kv => kv.Key), Is.EqualTo(new[] { "hero_a" }), "failed heroes never become the reference");
        Assert.That(json["heroes"]!["hero_a"]!.AsObject().Select(static kv => kv.Key), Is.EquivalentTo(new[]
        {
            "name", "model", "model_crc", "bones", "clips", "missing_clips", "weapon", "weapon_confidence", "height_m", "weapon_to_hand_m",
        }));
        Assert.That(Baseline.FromJson(baseline.ToJson()).Heroes["hero_a"].Clips, Is.EqualTo(100));
    }

    [Test]
    public void ReportHasEverySection()
    {
        var run = Run(Hero("hero_a", "A"), Hero("hero_b", "B", errors: [new DoctorProblem(FailureKind.MissingDependency, "gone.vmdl")]));
        var findings = BaselineComparer.Compare(null, run);
        var blender = new Dictionary<string, BlenderHeroCheck> { ["hero_a"] = new("hero_a", true, 1.8, 1, 0.01, 0.02, []) };

        var report = PatchReport.Write(run, findings, null, blender);

        Assert.That(report, Does.Contain("# Patch report: Deadlock build 6920"));
        Assert.That(report, Does.Contain("**Result: failures** (exit 2)"));
        Assert.That(report, Does.Contain("### Errors (1)"));
        Assert.That(report, Does.Contain("| A | 100 | 100 | gun (high) | weapon_stand_idle |"));
        Assert.That(report, Does.Contain("ok, 1.80 m, weapon 2 cm from a hand"));
        Assert.That(report, Does.Contain("| B | 100 | 100 |").And.Contain("**failed**"));
    }

    private static BlenderHeroCheck Blender(string id, double height = 2.0, double? weapon = 0.05, bool ok = true) =>
        new(id, ok, height, 1, 0.0, weapon, ok ? [] : ["meshes not bound to the armature: body"]);

    [Test]
    public void FloatingWeaponWarnsUntilTheBaselineAcceptsIt()
    {
        var hero = Hero("hero_a", "A");
        var run = Run(hero) with { GameBuild = 6916 };
        var far = new Dictionary<string, BlenderHeroCheck> { ["hero_a"] = Blender("hero_a", weapon: 0.32) };

        var first = BaselineComparer.Compare(BaselineOf(hero), run, blender: far);
        Assert.That(first.Single().Severity, Is.EqualTo(Severity.Warning));
        Assert.That(first.Single().Category, Is.EqualTo("Weapon position"));

        var accepted = Baseline.From(run, far) with { GameBuild = 6916 };
        Assert.That(accepted.Heroes["hero_a"].WeaponToHandM, Is.EqualTo(0.32));
        Assert.That(BaselineComparer.Compare(accepted, run, blender: far).Single().Severity, Is.EqualTo(Severity.Note));

        var further = new Dictionary<string, BlenderHeroCheck> { ["hero_a"] = Blender("hero_a", weapon: 0.60) };
        Assert.That(BaselineComparer.Compare(accepted, run, blender: further).Single().Severity, Is.EqualTo(Severity.Warning));
    }

    [Test]
    public void HeightChangeAndBlenderFailureAreReported()
    {
        var hero = Hero("hero_a", "A");
        var run = Run(hero) with { GameBuild = 6916 };
        var baseline = Baseline.From(run, new Dictionary<string, BlenderHeroCheck> { ["hero_a"] = Blender("hero_a", height: 2.0) }) with { GameBuild = 6916 };

        var taller = BaselineComparer.Compare(baseline, run, blender: new Dictionary<string, BlenderHeroCheck> { ["hero_a"] = Blender("hero_a", height: 2.5) });
        Assert.That(taller.Single().Message, Does.Contain("2.00 m -> 2.50 m"));

        var broken = BaselineComparer.Compare(baseline, run, blender: new Dictionary<string, BlenderHeroCheck> { ["hero_a"] = Blender("hero_a", ok: false) });
        Assert.That(broken.Single().Category, Is.EqualTo("Blender import"));
        Assert.That(BaselineComparer.ExitCode(broken), Is.EqualTo(2));
    }

    [Test]
    public void UpdatingWithoutBlenderKeepsTheMeasurements()
    {
        var run = Run(Hero("hero_a", "A")) with { GameBuild = 6916 };
        var measured = Baseline.From(run, new Dictionary<string, BlenderHeroCheck> { ["hero_a"] = Blender("hero_a", height: 2.2, weapon: 0.4) });
        var updated = Baseline.From(run, null, measured);
        Assert.That((updated.Heroes["hero_a"].HeightM, updated.Heroes["hero_a"].WeaponToHandM), Is.EqualTo((2.2, 0.4)));
    }

    [Test]
    public void BlenderResultParses()
    {
        var check = BlenderHeroCheck.FromJson("hero_a", """
            { "ok": false, "problems": ["height 0.2 m"], "warnings": ["far"], "checks": { "height_m": 0.2, "actions": ["a"], "frozen_share": 0.5, "weapon_to_hand_m": null }, "extra": 1 }
            """);
        Assert.That(check, Is.EqualTo(new BlenderHeroCheck("hero_a", false, 0.2, 1, 0.5, null, check.Problems) { Warnings = check.Warnings }));
        Assert.That(check.Problems, Is.EqualTo(new[] { "height 0.2 m" }));
        Assert.That(check.Warnings, Is.EqualTo(new[] { "far" }));
    }
}
