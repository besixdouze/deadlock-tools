using DeadlockTools.Core.Weapons;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>
/// Synthetic rigs shaped like the cases found in the game files (build 6916): a gun mesh on weapon_hand bones,
/// a gun section inside the body mesh, a weapon reached only through a muzzle attachment, and a hero that
/// shoots from the hand. The bone names are invented for the test; nothing here comes from game files.
/// </summary>
public class WeaponDetectorTests
{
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
        new("weaponPivot", 0),           // 9
        new("gun_barrel", 9),            // 10
        new("weaponHand_L", 9),          // 11 IK helper under the weapon
        new("hand_R", 2),                // 12
        new("glove", 12),                // 13 a weapon that is not named as one
        new("reload_hinge", 13),         // 14
        new("muzzle_flash_1", 14),       // 15
        new("finger_index_end_R", 12),   // 16
        new("rider_hand_R", 2),          // 17
        new("rider_weapon_hand_R", 17),  // 18
        new("gunMain_0", 12),            // 19
    ];

    private static readonly AttachmentRef[] Muzzles =
    [
        new("muzzle_flash_1", ["muzzle_flash_1"]),
        new("muzzle_flash", ["finger_index_end_R"]),
        new("aim", ["root_motion"]),
    ];

    [Test]
    public void WeaponBonesComeFromNamesWithChildrenAndSkipHelpers()
    {
        var names = WeaponDetector.FindWeaponBones(Bones, []).Select(i => Bones[i].Name).Order().ToList();
        Assert.That(names, Is.EqualTo(new[] { "gun_barrel", "gunMain_0", "magazine_L", "rider_weapon_hand_R", "weapon_hand_L", "weaponPivot" }));
    }

    [Test]
    public void MuzzleChainClimbsToTheLimb()
    {
        var sources = new List<WeaponBoneSource>();
        var names = WeaponDetector.FindWeaponBones(Bones, Muzzles, sources).Select(i => Bones[i].Name).ToHashSet();

        Assert.That(names, Does.Contain("glove").And.Contain("reload_hinge").And.Contain("muzzle_flash_1"));
        Assert.That(names, Does.Not.Contain("hand_R"), "stops at the hand that holds it");
        Assert.That(names, Does.Not.Contain("finger_index_end_R"), "a muzzle on a finger means the hero shoots from the hand");
        Assert.That(sources.Single(s => s.Root == "glove").Why, Does.Contain("muzzle_flash_1"));
    }

    [Test]
    public void WholeMeshOnWeaponBonesIsHigh()
    {
        var gun = Mesh(1, "haze_gun_l", Section("gun", (4, 0.8), (5, 0.2)));
        var body = Mesh(0, "body", Section("body", (2, 0.9), (3, 0.1)));

        var result = WeaponDetector.Detect(Bones, [body, gun]);

        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.High));
        Assert.That(result.Parts, Is.EqualTo(new[] { new WeaponPart("haze_gun_l", null) }));
        Assert.That(result.Bones, Is.EqualTo(new[] { "weapon_hand_L", "magazine_L" }));
    }

    [Test]
    public void GunSectionInsideTheBodyIsAPart()
    {
        var body = Mesh(0, "body", Section("upper", (2, 1.0)), Section("gun", (10, 1.0)), Section("gun_vial", (9, 1.0)));

        var result = WeaponDetector.Detect(Bones, [body]);

        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.High));
        Assert.That(result.Parts, Is.EqualTo(new[] { new WeaponPart("body", "gun"), new WeaponPart("body", "gun_vial") }));
        Assert.That(result.Meshes, Is.EqualTo(new[] { "body" }));
    }

    [Test]
    public void GloveFoundOnlyThroughTheMuzzleIsHigh()
    {
        var lash = Mesh(0, "lash_body", Section("lash_glove", (13, 0.55), (14, 0.25), (12, 0.2)), Section("lash_body", (2, 1.0)));

        Assert.That(WeaponDetector.Detect(Bones, [lash]).Confidence, Is.EqualTo(WeaponConfidence.NotFound), "without attachments");

        var result = WeaponDetector.Detect(Bones, [lash], Muzzles);
        Assert.That(result.Parts, Is.EqualTo(new[] { new WeaponPart("lash_body", "lash_glove") }));
        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.High));
    }

    [Test]
    public void ExactlyHalfIsHigh() =>
        Assert.That(WeaponDetector.Detect(Bones, [Mesh(0, "thing", Section("a", (4, 0.5), (2, 0.5)))]).Confidence, Is.EqualTo(WeaponConfidence.High));

    [Test]
    public void LowWeightWithWeaponNameIsMedium()
    {
        var result = WeaponDetector.Detect(Bones, [Mesh(0, "yamato_sword", Section("steel", (2, 0.9), (4, 0.1)))]);

        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.Medium));
        Assert.That(result.Parts, Is.EqualTo(new[] { new WeaponPart("yamato_sword", null) }));
    }

    [Test]
    public void OnlyTheSectionsOwnMaterialHints()
    {
        // A rider mesh with a gun material must not turn the rider's body section into a weapon.
        var rider = Mesh(0, "rider", Section("rider_gun", (2, 1.0)), Section("rider_shape", (2, 1.0)));

        var result = WeaponDetector.Detect(Bones, [rider]);

        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.Medium));
        Assert.That(result.Parts, Is.EqualTo(new[] { new WeaponPart("rider", "rider_gun") }));
    }

    [Test]
    public void PrefixedWeaponBoneIsFound()
    {
        var rider = Mesh(0, "rider", Section("rider_gun", (18, 1.0)), Section("rider_shape", (17, 1.0)));
        var result = WeaponDetector.Detect(Bones, [rider]);

        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.High));
        Assert.That(result.Parts, Is.EqualTo(new[] { new WeaponPart("rider", "rider_gun") }));
    }

    [Test]
    public void NameHintsUseWholeTokens()
    {
        // "elbow" contains "bow", "gunther" contains "gun".
        var mesh = Mesh(0, "elbow_pad_gunther", Section("elbow", (2, 1.0)));
        Assert.That(WeaponDetector.Detect(Bones, [mesh]).Confidence, Is.EqualTo(WeaponConfidence.NotFound));
    }

    [TestCase("gunMain_0", true)]
    [TestCase("rider_weapon_hand_R", true)]
    [TestCase("weaponPivot", true)]
    [TestCase("gunther", false)]
    [TestCase("shotgun_shell", false)]
    public void BoneNameTokens(string name, bool weapon) =>
        Assert.That(WeaponDetector.IsWeaponBoneName(name), Is.EqualTo(weapon));

    [TestCase("hand_R", true)]
    [TestCase("finger_index_end_L", true)]
    [TestCase("rider_hand_R", true)]
    [TestCase("glove", false)]
    [TestCase("reload_hinge", false)]
    [TestCase("gunMain_0", false)]
    public void SidedBones(string name, bool sided) =>
        Assert.That(WeaponDetector.IsSided(name), Is.EqualTo(sided));

    [Test]
    public void NothingFoundSaysWhy()
    {
        var result = WeaponDetector.Detect(Bones, [Mesh(0, "body", Section("body", (2, 1.0)))], Muzzles);

        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.NotFound));
        Assert.That(result.Parts, Is.Empty);
        Assert.That(result.Explanation, Does.Contain("finger_index_end_R"), "names where the muzzle sits");
    }

    [Test]
    public void UnskinnedSectionIsReported()
    {
        var result = WeaponDetector.Detect(Bones, [Mesh(0, "flask", new SectionWeights("flask", 100, new Dictionary<int, double>()))]);
        Assert.That(result.Sections.Single().Reason, Does.Contain("no skin weights"));
    }

    [Test]
    public void HelperWeightDoesNotCount()
    {
        var mesh = Mesh(0, "ik_proxy", Section("ik", (6, 0.5), (8, 0.5)));
        Assert.That(WeaponDetector.Detect(Bones, [mesh]).Confidence, Is.EqualTo(WeaponConfidence.NotFound));
    }

    [Test]
    public void OverrideWinsAndCanNameASection()
    {
        var body = Mesh(0, "body", Section("upper", (2, 1.0)), Section("staff", (2, 1.0)));
        var result = WeaponDetector.Detect(Bones, [Mesh(1, "haze_gun_l", Section("gun", (4, 1.0))), body], null, ["body:staff"]);

        Assert.That(result.Confidence, Is.EqualTo(WeaponConfidence.Override));
        Assert.That(result.Parts, Is.EqualTo(new[] { new WeaponPart("body", "staff") }));
        Assert.That(result.Explanation, Is.EqualTo("Set by overrides.json."));
    }

    [Test]
    public void OverrideNamingAMissingMeshIsReported()
    {
        var result = WeaponDetector.Detect(Bones, [Mesh(0, "body", Section("body", (2, 1.0)))], null, ["nope"]);
        Assert.That(result.Explanation, Does.Contain("nope"));
    }

    [TestCase("haze_gun_l", "haze_gun_l", null)]
    [TestCase("body:mina_gun", "body", "mina_gun")]
    public void PartsParseAndPrint(string text, string mesh, string? material)
    {
        var part = WeaponPart.Parse(text);
        Assert.That(part, Is.EqualTo(new WeaponPart(mesh, material)));
        Assert.That(part.ToString(), Is.EqualTo(text));
    }

    private static SectionWeights Section(string material, params (int Bone, double Weight)[] weights) =>
        new(material, 10, weights.ToDictionary(static w => w.Bone, static w => w.Weight));

    private static MeshWeights Mesh(int index, string name, params SectionWeights[] sections) => new(index, name, sections, []);
}
