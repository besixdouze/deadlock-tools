using DeadlockTools.Core.Weapons;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class WeaponDetectorTests
{
    // A small synthetic rig shaped like a Deadlock hero: two roots, a weapon bone under the hand, helpers.
    private static readonly BoneRef[] Bones =
    [
        new("root_motion", -1),          // 0
        new("pelvis", -1),               // 1
        new("spine_1", 1),               // 2
        new("hand_L", 2),                // 3
        new("weapon_hand_L", 3),         // 4
        new("magazine_L", 4),            // 5
        new("weapon_target_hand_L", 2),  // 6
        new("weaponHier_JNT", 2),        // 7
        new("weaponHier_R_IKTARGET", 7), // 8
        new("weapon", 0),                // 9
        new("gun_barrel", 9),            // 10
        new("weaponHand_L", 3),          // 11
    ];

    [Test]
    public void WeaponBonesIncludeChildrenAndSkipHelpers()
    {
        var names = WeaponDetector.FindWeaponBones(Bones).Select(i => Bones[i].Name).Order().ToList();
        Assert.That(names, Is.EqualTo(new[] { "gun_barrel", "magazine_L", "weapon", "weapon_hand_L" }));
    }

    [Test]
    public void MeshMostlyOnWeaponBonesIsHigh()
    {
        var gun = Mesh(1, "haze_gun_l", (4, 0.8), (5, 0.2));
        var body = Mesh(0, "body", (2, 0.9), (3, 0.1));

        var result = WeaponDetector.Detect(Bones, [body, gun]);

        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.High));
        Assert.That(result.Meshes, Is.EqualTo(new[] { "haze_gun_l" }));
        Assert.That(result.Bones, Is.EqualTo(new[] { "weapon_hand_L", "magazine_L" }));
    }

    [Test]
    public void ExactlyHalfIsHigh()
    {
        var mesh = Mesh(0, "thing", (4, 0.5), (2, 0.5));
        Assert.That(WeaponDetector.Detect(Bones, [mesh]).Confidence, Is.EqualTo(WeaponConfidence.High));
    }

    [Test]
    public void LowWeightWithWeaponNameIsMedium()
    {
        var mesh = Mesh(0, "yamato_sword", (2, 0.9), (4, 0.1));
        var result = WeaponDetector.Detect(Bones, [mesh]);

        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.Medium));
        Assert.That(result.Meshes, Is.EqualTo(new[] { "yamato_sword" }));
    }

    [Test]
    public void MaterialNameCanHintToo()
    {
        var mesh = new MeshWeights(0, "mesh_03", new Dictionary<int, double> { [2] = 1 }, ["models/x/materials/talon_bow.vmat"], []);
        Assert.That(WeaponDetector.Detect(Bones, [mesh]).Confidence, Is.EqualTo(WeaponConfidence.Medium));
    }

    [Test]
    public void NameHintsUseWholeTokens()
    {
        // "elbow" contains "bow", "gunther" contains "gun".
        var mesh = Mesh(0, "elbow_pad_gunther", (2, 1.0));
        Assert.That(WeaponDetector.Detect(Bones, [mesh]).Confidence, Is.EqualTo(WeaponConfidence.NotFound));
    }

    [Test]
    public void NothingFoundSaysWhy()
    {
        var result = WeaponDetector.Detect(Bones, [Mesh(0, "body", (2, 1.0))]);

        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.NotFound));
        Assert.That(result.Meshes, Is.Empty);
        Assert.That(result.Explanation, Is.Not.Empty);
    }

    [Test]
    public void HelperWeightDoesNotCount()
    {
        var mesh = Mesh(0, "ik_proxy", (6, 0.5), (8, 0.5));
        Assert.That(WeaponDetector.Detect(Bones, [mesh]).Confidence, Is.EqualTo(WeaponConfidence.NotFound));
    }

    [Test]
    public void OverrideWins()
    {
        var gun = Mesh(1, "haze_gun_l", (4, 1.0));
        var result = WeaponDetector.Detect(Bones, [gun, Mesh(2, "katana", (2, 1.0))], ["katana"]);

        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.Override));
        Assert.That(result.Meshes, Is.EqualTo(new[] { "katana" }));
    }

    [Test]
    public void OverrideNamingAMissingMeshIsReported()
    {
        var result = WeaponDetector.Detect(Bones, [Mesh(0, "body", (2, 1.0))], ["nope"]);
        Assert.That(result.Explanation, Does.Contain("nope"));
    }

    private static MeshWeights Mesh(int index, string name, params (int Bone, double Weight)[] weights) =>
        new(index, name, weights.ToDictionary(static w => w.Bone, static w => w.Weight), [], []);
}
