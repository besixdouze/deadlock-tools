using DeadlockTools.Core.Clips;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class ClipGrouperTests
{
    [TestCase("weapon_stand_idle", "Idle")]
    [TestCase("item_stand_idle", "Idle")]
    [TestCase("weapon_run_n", "Movement")]
    [TestCase("weapon_crouch_run_ne", "Movement")]
    [TestCase("hideout_crouch_walk_sw", "Movement")]
    [TestCase("jump_ground", "Jump")]
    [TestCase("aim_weapon_idle", "Aim")]
    [TestCase("ability_bullet_flurry", "Abilities")]
    [TestCase("ui_hero_reveal", "Interface")]
    [TestCase("stun_medium_forward", "Hit and death")]
    [TestCase("melee_parry", "Attack")]
    public void GroupsByWholeTokens(string clip, string group) =>
        Assert.That(ClipGrouper.GroupOf(clip), Is.EqualTo(group));

    [Test]
    public void SubstringsDoNotMatch()
    {
        // "hair" contains "air", "stunt" contains "stun", "running" contains "run".
        Assert.That(ClipGrouper.GroupOf("hair_flip"), Is.EqualTo(ClipGrouper.Other));
        Assert.That(ClipGrouper.GroupOf("stunt_double"), Is.EqualTo(ClipGrouper.Other));
        Assert.That(ClipGrouper.GroupOf("running"), Is.EqualTo(ClipGrouper.Other));
    }

    [Test]
    public void UnknownClipsGoToOther() =>
        Assert.That(ClipGrouper.GroupOf("wall_attach_left"), Is.EqualTo(ClipGrouper.Other));

    [Test]
    public void EveryClipGetsAGroupThatIsDisplayed()
    {
        string[] names = ["", "_", "a", "idle", "x_y_z", "weapon_run_n", "aim_weapon_idle.vnmclip+non_additive"];
        foreach (var name in names)
        {
            Assert.That(ClipGrouper.GroupsInDisplayOrder, Does.Contain(ClipGrouper.GroupOf(name)), name);
        }
    }

    [Test]
    public void TwinsAreTokenizedByTheirBaseName() =>
        Assert.That(ClipGrouper.Tokenize("aim_weapon_idle.vnmclip+non_additive"), Is.EqualTo(new[] { "aim", "weapon", "idle" }));

    [Test]
    public void TokensIgnoreCase() =>
        Assert.That(ClipGrouper.GroupOf("Weapon_RUN_N"), Is.EqualTo("Movement"));
}

public class ClipNameTests
{
    [TestCase("models/heroes_staging/haze/clips/weapon_stand_idle.vnmclip", "models/heroes_staging/haze/clips/weapon_stand_idle", "weapon_stand_idle")]
    [TestCase("models/heroes_staging/haze/clips/aim_weapon_idle.vnmclip+non_additive.vnmclip",
        "models/heroes_staging/haze/clips/aim_weapon_idle.vnmclip+non_additive", "aim_weapon_idle.vnmclip+non_additive")]
    [TestCase("models/a.b/clips/run", "models/a.b/clips/run", "run")]
    public void GltfNameDropsOnlyTheFinalExtension(string path, string gltfName, string leaf)
    {
        Assert.That(ClipNames.GltfName(path), Is.EqualTo(gltfName));
        Assert.That(ClipNames.LeafName(path), Is.EqualTo(leaf));
    }

    [Test]
    public void ClipInfoExposesNamesAndGroup()
    {
        var clip = new ClipInfo("models/heroes_staging/haze/clips/jump_ground.vnmclip", 26, 30, 0.8333f, false, "haze.vnmskel", true);
        Assert.That(clip.Name, Is.EqualTo("jump_ground"));
        Assert.That(clip.GltfName, Is.EqualTo("models/heroes_staging/haze/clips/jump_ground"));
        Assert.That(clip.Group, Is.EqualTo("Jump"));
    }
}

public class ClipPresetTests
{
    private static ClipInfo Clip(string leaf, int frames = 30, bool additive = false) =>
        new($"models/heroes/example/clips/{leaf}.vnmclip", frames, 30, frames / 30f, additive, "example.vnmskel", true);

    // Names as Haze's graphs have them (build 6916), trimmed to the ones that compete.
    private static readonly ClipInfo[] HazeLike =
    [
        Clip("weapon_stand_idle"), Clip("item_stand_idle"), Clip("weapon_crouch_idle", frames: 1),
        Clip("hideout_crouch_walk_n"), Clip("hideout_crouch_walk_center"),
        Clip("weapon_run_center"), Clip("weapon_run_n"), Clip("invis_run_n"), Clip("weapon_crouch_run_n"),
        Clip("jump_zipline"), Clip("jump_ground"), Clip("jump_hideout_start"), Clip("dash_air_forward"),
        Clip("in_air_loop_down"), Clip("jump_hideout_in_air_loop"),
        Clip("landing_impact_idle", additive: true),
        Clip("shoot_idle_l", additive: true), Clip("ability_bullet_flurry"),
    ];

    [Test]
    public void EssentialsTakeTheStartClipAndOnePlainClipPerMotion()
    {
        var names = ClipPresets.Essentials(HazeLike, null).Select(static c => c.Name);

        // No plain walk: the crouch walk is the only one. No landing: the only one is an offset clip.
        Assert.That(names, Is.EqualTo(new[] { "weapon_stand_idle", "hideout_crouch_walk_n", "weapon_run_n", "jump_ground", "in_air_loop_down" }));
    }

    [Test]
    public void EssentialsFollowTheStartClipOverride()
    {
        var names = ClipPresets.Essentials(HazeLike, "item_stand_idle").Select(static c => c.Name).ToList();
        Assert.That(names[0], Is.EqualTo("item_stand_idle"));
        Assert.That(names, Does.Contain("weapon_run_n"), "no item run exists, so the forward run with the fewest tokens");
    }

    [Test]
    public void AllMovementIsTheIdleMovementAndJumpGroups()
    {
        var groups = ClipPresets.Select(ClipPreset.AllMovement, HazeLike, null).Select(static c => c.Group).Distinct();
        Assert.That(groups, Is.EquivalentTo(new[] { "Idle", "Movement", "Jump" }));
    }

    [Test]
    public void EverythingIsEveryClip() =>
        Assert.That(ClipPresets.Select(ClipPreset.Everything, HazeLike, null), Is.EqualTo(HazeLike));

    [Test]
    public void EssentialsOfNoClipsIsEmpty() =>
        Assert.That(ClipPresets.Essentials([], null), Is.Empty);
}
