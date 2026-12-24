using DeadlockTools.Core;
using DeadlockTools.Core.Props;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class PropRulesTests
{
    [TestCase("npc_trooper_neutral", "neutral_barrel_01_weak", PropKind.Creatures)]
    [TestCase("npc_neutral_sinners_sacrifice", "neutral_sinners_sacrifice", PropKind.Creatures)]
    [TestCase("npc_neutral_sinners_sacrifice_hideout", "x", PropKind.Creatures)]
    [TestCase("npc_neutral_hideout_cat", "npc_neutral_hideout_cat", PropKind.Other)]
    [TestCase("npc_super_neutral", "npc_super_neutral", PropKind.TroopersAndBosses)]
    [TestCase("npc_boss_tier2", "npc_boss_tier2", PropKind.TroopersAndBosses)]
    [TestCase("npc_trooper", "trooper_medic", PropKind.TroopersAndBosses)]
    [TestCase("destroyable_building", "destroyable_building", PropKind.TroopersAndBosses)]
    [TestCase("citadel_breakable_prop", "citadel_breakable_jar_01", PropKind.Breakables)]
    [TestCase("citadel_pickup_gold", "small_gold_pickup", PropKind.Pickups)]
    [TestCase("", "citadel_item_powerup_spawner", PropKind.Pickups)]
    [TestCase("citadel_bounce_pad", "citadel_bounce_pad", PropKind.Other)]
    public void TheEngineClassDecidesTheGroup(string recordClass, string key, PropKind expected) =>
        Assert.That(PropRules.KindOf(recordClass, key), Is.EqualTo(expected));

    [TestCase("models/furniture/chair_wood_01.vmdl", PropKind.Scenery)]
    [TestCase("models/architecture/arch_gov/chair_bank_01.vmdl", PropKind.Buildings)]
    [TestCase("models/heroes_staging/haze/haze.vmdl", null)]
    [TestCase("models/items/item_crate/piece_01.vmdl", null)]
    [TestCase("models/props_gameplay/wooden_crate_02/piece.vmdl", null)]
    [TestCase("models/particle/blend/artist_brush.vmdl", null)]
    [TestCase("models/props/masterpiece_painting.vmdl", PropKind.Scenery)]
    public void ModelsNoListNamesAreSceneryUnlessTheyArePartsOfSomething(string path, PropKind? expected) =>
        Assert.That(PropRules.KindOfUnlisted(path), Is.EqualTo(expected));

    [TestCase("Barrel Mimic III", "Barrel Mimic")]
    [TestCase("Overseer I", "Overseer")]
    [TestCase("Sinner's Sacrifice", "Sinner's Sacrifice")]
    [TestCase("VIVI", "VIVI")]
    public void RanksOfOneCreatureShareItsName(string official, string expected) =>
        Assert.That(PropRules.WithoutRank(official), Is.EqualTo(expected));

    [Test]
    public void EveryNameIsUnique()
    {
        var named = PropRules.Name(
        [
            new("models/npc/neutral_plant_small_01/neutral_plant_small_01.vmdl", PropKind.Creatures, "Crabbage Pot I"),
            new("models/npc/neutral_plant_large_01/neutral_plant_large_01.vmdl", PropKind.Creatures, "Crabbage Pot II"),
            new("models/npc/neutral_plant_large_01/neutral_plant_large_01.vmdl", PropKind.Creatures, "Crabbage Pot III"),
            new("models/npc/lantern.vmdl", PropKind.Creatures, "Festival Spirit I"),
            new("models/npc/lantern_elite.vmdl", PropKind.Creatures, "Festival Spirit III"),
            new("models/items/item_crate.vmdl", PropKind.Breakables),
            new("models/props_street/barrel_01.vmdl", PropKind.Scenery),
            new("models/props_industrial/barrel_01.vmdl", PropKind.Scenery),
            new("models/a/x/lamp.vmdl", PropKind.Scenery),
            new("models/b/x/lamp.vmdl", PropKind.Scenery),
        ]);

        Assert.That(named.Select(static p => p.Name), Is.EqualTo(new[]
        {
            "Crabbage Pot (large)", "Crabbage Pot (small)", "Festival Spirit", "Festival Spirit (elite)", "Item Crate",
            "Barrel 01 (props industrial)", "Barrel 01 (props street)", "Lamp (a x lamp)", "Lamp (b x lamp)",
        }));
        Assert.That(named[0].NameIsOfficial, Is.True);
        Assert.That(named[4], Is.EqualTo(new PropSummary("items/item_crate", "Item Crate", false, "models/items/item_crate.vmdl", PropKind.Breakables)));
    }

    [Test]
    public void ALaterRecordCanNameAModelTheFirstLeftUnnamed()
    {
        var named = PropRules.Name(
        [
            new("models/npc/guardian_a.vmdl", PropKind.TroopersAndBosses),
            new("models/npc/guardian_a.vmdl", PropKind.Other, "Guardian"),
        ]);
        Assert.That(named, Is.EqualTo(new[] { new PropSummary("npc/guardian_a", "Guardian", true, "models/npc/guardian_a.vmdl", PropKind.TroopersAndBosses) }));
    }

    [TestCase("sinner", true)]
    [TestCase("vault", true, Description = "a word of the path")]
    [TestCase("sacrifice vault", true, Description = "spaces for the path's underscores")]
    [TestCase("creature", true, Description = "its group")]
    [TestCase("crate", false)]
    public void SearchLooksAtNamePathAndGroup(string word, bool expected) =>
        Assert.That(PropRules.Matches(new("props_gameplay/sinners_sacrifice_vault/sinners_sacrifice", "Sinner's Sacrifice", true, "models/x.vmdl", PropKind.Creatures), word), Is.EqualTo(expected));
}
