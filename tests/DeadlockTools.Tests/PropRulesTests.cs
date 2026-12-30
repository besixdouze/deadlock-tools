using DeadlockTools.Core;
using DeadlockTools.Core.Heroes;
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
    [TestCase("models/items/item_crate/piece_01.vmdl", null)]
    [TestCase("models/props_gameplay/wooden_crate_02/piece.vmdl", null)]
    [TestCase("models/particle/generic_cone_model_fx.vmdl", null)]
    [TestCase("models/dev/box.vmdl", null)]
    [TestCase("models/props/masterpiece_painting.vmdl", PropKind.Scenery)]
    public void ModelsNoListNamesAreSceneryUnlessTheyArePartsOfSomething(string path, PropKind? expected) =>
        Assert.That(PropRules.Unlisted(path, Owners, new HashSet<string>())?.Kind, Is.EqualTo(expected));

    /// <summary>Records as the game has them: an ID, a model with another name, and records in development on a borrowed model.</summary>
    private static readonly HeroOwners Owners = new(
    [
        Hero("hero_bookworm", "Paige", "heroes_wip/bookworm/bookworm"),
        Hero("hero_forge", "McGinnis", "heroes_wip/mcginnis/mcginnis"),
        Hero("hero_ghost", "Lady Geist", "heroes_wip/geist/geist"),
        Hero("hero_orion", "Grey Talon", "heroes_staging/archer/archer"),
        Hero("hero_nano", "Calico", "heroes_staging/nano/nano_v2/nano"),
        Hero("hero_familiar", "Rem", "heroes_wip/familiar/familiar_wip"),
        Hero("hero_doorman", "The Doorman", "heroes_wip/doorman_v2/doorman"),
        Hero("hero_dynamo", "Dynamo", "heroes_wip/dynamo/dynamo"),
        Hero("hero_wraith", "Wraith", "heroes_wip/wraith/wraith"),
        Hero("hero_lash", "Lash", "heroes_wip/lash/lash"),
        Hero("hero_skyrunner", "Skyrunner", "heroes_wip/lash/lash", released: false),
        Hero("hero_kali", "Kali", "heroes_wip/gen_man/gen_man", released: false),
        Hero("hero_opera", "Opera", "heroes_wip/gen_man/gen_man", released: false),
        Hero("hero_base", "hero_base", "heroes_wip/gen_man/gen_man", released: false, named: false),
    ]);

    private static HeroSummary Hero(string id, string name, string model, bool released = true, bool named = true) =>
        new(id, name, named, $"models/{model}.vmdl", released ? HeroRules.ReleasedState : null, Disabled: false, InDevelopment: !released, WeaponAbility: null);

    // By the folder's or the file's name: the ID, the model's file name, or the name players see.
    [TestCase("heroes_wip/bookworm/bookworm_dragon_fullbody", "Paige Dragon Fullbody")]
    [TestCase("heroes_wip/mcginnis/healing_canister/healing_canister", "McGinnis Healing Canister")]
    [TestCase("heroes_staging/ghost/ghost_spectre_hand", "Lady Geist Spectre Hand")]
    [TestCase("heroes_staging/grey_talon/grey_talon_owl", "Grey Talon Owl")]
    [TestCase("heroes_staging/nano/roller/calico_clawball_bomb", "Calico Clawball Bomb")]
    [TestCase("heroes_staging/archer_v2/archer_v2", "Grey Talon V2")]
    [TestCase("heroes_staging/prof_dynamo/prof_dynamo", "Dynamo Prof")]
    [TestCase("heroes_wip/wraith/wraith_card_fx_model", "Wraith Card")]
    [TestCase("heroes_wip/wraith/wraith_fx", "Wraith Fx")]
    [TestCase("abilities/doorman_key_fx_model", "The Doorman Key")]
    [TestCase("abilities/lash_flog_whip_fx", "Lash Flog Whip")]
    [TestCase("abilities/kali_boomerang", "Kali Boomerang")]
    // Weapons and shields have a group of their own.
    [TestCase("particle/bookworm_mace", "Paige Mace", PropKind.Weapons)]
    [TestCase("heroes_staging/astro/astro_gun", "Astro Gun", PropKind.Weapons)]
    [TestCase("abilities/riot_shield", "Riot Shield", PropKind.Weapons)]
    [TestCase("weapons/grenade/grenade", "Grenade", PropKind.Weapons)]
    [TestCase("weapons/hornet/hornet_trash_drone", "Hornet Trash Drone")]
    // A model of the hero that no hero uses any more.
    [TestCase("heroes_staging/ghost/ghost", "Lady Geist (other model)")]
    [TestCase("heroes_wip/familiar/familiar", "Rem (other model)")]
    // No hero is named: the file's own name, never a guess.
    [TestCase("heroes_staging/engineer/turret/turret_carry", "Turret Carry")]
    [TestCase("abilities/magic_carpet", "Magic Carpet")]
    [TestCase("abilities/ghost_trail", "Ghost Trail")]
    [TestCase("heroes_staging/gen_man/gen_man_hat", "Gen Man Hat")]
    public void AbilitiesAndOldModelsAreNamedAfterTheirHero(string id, string name, PropKind kind = PropKind.HeroItems)
    {
        var record = PropRules.Unlisted($"models/{id}.vmdl", Owners, new HashSet<string>());
        Assert.That(record?.Kind, Is.EqualTo(kind));
        Assert.That(PropRules.Name([record!]).Single(), Is.EqualTo(new PropSummary(id, name, false, $"models/{id}.vmdl", kind)));
    }

    [TestCase("heroes_wip/bookworm/bookworm", TestName = "a hero's own model")]
    [TestCase("heroes_wip/gen_man/gen_man", TestName = "the model of heroes in development")]
    [TestCase("heroes_wip/nurse/nurse_ampoule/piece_01", TestName = "a numbered piece")]
    [TestCase("heroes_wip/necro/zombie/upperbody_l1", TestName = "a piece in the folder of its model")]
    [TestCase("heroes_wip/artist/pickscreen/papers_a", TestName = "a piece of the menus, by its folder")]
    [TestCase("heroes_wip/lash/lash_bg", TestName = "a piece of the menus, by its name")]
    [TestCase("heroes/_prefabs/camera_poses", TestName = "a tool of the makers")]
    [TestCase("particle/ghost_pigeon", TestName = "an effect that only shares a hero's ID")]
    [TestCase("particle/wraith_card_fx_model", TestName = "an effect of a hero")]
    [TestCase("abilities/generic_swirl_model_fx", TestName = "a shape for effects that is no hero's")]
    [TestCase("abilities/debug_arrows_model", TestName = "a drawing aid of the makers")]
    public void WhatIsNoThingOfItsOwnStaysOut(string id) =>
        Assert.That(PropRules.Unlisted($"models/{id}.vmdl", Owners, new HashSet<string> { "heroes_wip/necro/zombie" }), Is.Null);

    // The unit list has the heroes' summons too, under the engine class of a creature or a trooper.
    [TestCase("heroes_wip/mcginnis/turret/turret", null, PropKind.HeroItems, "McGinnis Turret")]
    [TestCase("heroes_staging/grey_talon/grey_talon_owl", null, PropKind.HeroItems, "Grey Talon Owl")]
    [TestCase("abilities/rabbit/rabbit", null, PropKind.HeroItems, "Rabbit")]
    [TestCase("heroes_staging/grey_talon/grey_talon_owl", "Spirit Owl", PropKind.Creatures, "Spirit Owl")]
    [TestCase("particle/snowman", null, PropKind.Creatures, "Snowman")]
    [TestCase("heroes_wip/gen_man/gen_man", null, PropKind.Creatures, "Gen Man")]
    [TestCase("npc/neutral_plant", null, PropKind.Creatures, "Neutral Plant")]
    public void SummonsOfTheUnitListGoToTheirHero(string id, string? official, PropKind kind, string name)
    {
        var record = PropRules.Listed(new PropRecord($"models/{id}.vmdl", PropKind.Creatures, official), Owners);
        Assert.That(PropRules.Name([record]).Single(), Is.EqualTo(new PropSummary(id, name, official is not null, $"models/{id}.vmdl", kind)));
    }

    [Test]
    public void TheSameThingInTwoFoldersKeepsItsHero()
    {
        var ids = new[] { "heroes_wip/bookworm/bookworm_horse_knight", "particle/bookworm_horse_knight" };
        var named = PropRules.Name(ids.Select(static i => PropRules.Unlisted($"models/{i}.vmdl", Owners, new HashSet<string>())!));
        Assert.That(named.Select(static p => p.Name), Is.EqualTo(new[] { "Paige Horse Knight (bookworm)", "Paige Horse Knight (particle)" }));
    }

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
