using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Props;
using DeadlockTools.Core.Weapons;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>How what a hero carries is sorted and named. The mesh, material and body group names are the game's (build 6965).</summary>
public class HeroThingsTests
{
    [Test]
    public void TheWeaponAndAnUmbrellaAreTwoThings()
    {
        var things = HeroThings.Of(Hero("hero_vampirebat", "Mina", "models/heroes_wip/vampirebat/vampirebat.vmdl",
            [Mesh("body", ["mina_body", "mina_gun", "mina_gun_vial"]), Mesh("umbrella", ["mina_umbrella"])],
            weapon: ["body:mina_gun", "body:mina_gun_vial"], held: ["umbrella"]));
        Assert.That(things.Select(Text), Is.EqualTo(new[] { "weapon|Weapon|body:mina_gun, body:mina_gun_vial", "umbrella|Umbrella|umbrella" }));
    }

    [Test]
    public void NamesComeFromTheGameWithoutTheHerosOwn()
    {
        Assert.That(Things("hero_atlas", "Abrams", "models/heroes_wip/abrams/abrams.vmdl", [Mesh("book_model", ["abrams_book"])], ["book_model"]), Is.EqualTo(new[] { "book|Book|book_model" }));
        Assert.That(Things("hero_nurse", "Nurse Harrow", "models/heroes_wip/nurse/nurse.vmdl",
            [Mesh("nurse_model", ["nurse_bag", "nurse_bag_eye", "nurse_cloak"], "default_@0_#&base"), Mesh("nurse_with_knees_model", ["nurse_bag", "nurse_bag_eye"], "default_@4_#&base_with_knees", shown: false)],
            ["nurse_model:nurse_bag", "nurse_model:nurse_bag_eye", "nurse_with_knees_model:nurse_bag", "nurse_with_knees_model:nurse_bag_eye"]),
            Is.EqualTo(new[] { "bag|Bag|nurse_model:nurse_bag, nurse_model:nurse_bag_eye" }), "the bag of the other body would lie inside the first");
        Assert.That(Things("hero_ratking", "Rat King", "models/heroes_wip/ratking/ratking.vmdl",
            [Mesh("ratking_minion0_model", ["ratking_minion2"]), Mesh("ratking_minion1_model", ["ratking_minion1"]), Mesh("ratking_minion2_model", ["ratking_minion0"])],
            ["ratking_minion0_model", "ratking_minion1_model", "ratking_minion2_model"]),
            Is.EqualTo(new[] { "minion_1|Minion 1|ratking_minion0_model", "minion_2|Minion 2|ratking_minion1_model", "minion_3|Minion 3|ratking_minion2_model" }), "they sit in one place until a clip moves them apart");
    }

    /// <summary>Yamato's sheathed sword and Grey Talon's quiver say weapon in their names, but no weapon bone moves them.</summary>
    [Test]
    public void WhatIsNamedAfterAWeaponCountsAsHeld()
    {
        Assert.That(Things("hero_yamato", "Yamato", "models/heroes_staging/yamato_v2/yamato.vmdl",
            [Mesh("yamato_weapon_beltscabbard", ["yamato_shape"]), Mesh("yamato_weapon_longhilt", ["yamato_shape"]), Mesh("yamato_weapon_both_sheathed", ["yamato_shape"], shown: false)],
            [], named: [("yamato_weapon_beltscabbard", "yamato_shape"), ("yamato_weapon_longhilt", "yamato_shape"), ("yamato_weapon_both_sheathed", "yamato_shape")]),
            Is.EqualTo(new[] { "beltscabbard_and_longhilt|Beltscabbard and Longhilt|yamato_weapon_beltscabbard, yamato_weapon_longhilt" }));
        Assert.That(Things("hero_orion", "Grey Talon", "models/heroes_staging/archer/archer.vmdl",
            [Mesh("archer_clip_inquiver_model", ["archer_bow"]), Mesh("archer_quiverclips_static_model", ["archer_bow"])],
            [], named: [("archer_clip_inquiver_model", "archer_bow"), ("archer_quiverclips_static_model", "archer_bow")]),
            Is.EqualTo(new[] { "quiver|Quiver|archer_clip_inquiver_model, archer_quiverclips_static_model" }));
        Assert.That(Things("hero_ghost", "Lady Geist", "models/heroes_wip/geist/geist.vmdl", [Mesh("ghost", ["geist_arm"], "default_@1_#&no_gun")],
            [], named: [("ghost", "geist_arm")]), Is.Empty, "a body group called no_gun does not make her arm one");
    }

    [Test]
    public void ChoicesOfOneBodyGroupAreNotShownTogether()
    {
        var belt = Hero("hero_ratking", "Rat King", "models/heroes_wip/ratking/ratking.vmdl",
            [Mesh("ammo_02", ["ratking_weapon"], "weapon_@2_#&ammo_02", shown: false), Mesh("ammo_full", ["ratking_weapon"], "weapon_@0_#&ammo_full"), Mesh("ratking_weapon_model", ["ratking_weapon"])],
            weapon: ["ratking_weapon_model", "ammo_full", "ammo_02"]);
        Assert.That(HeroThings.Of(belt).Single().Parts.Select(static p => p.ToString()), Is.EquivalentTo(new[] { "ratking_weapon_model", "ammo_full" }));

        var bebop = Hero("hero_bebop", "Bebop", "models/heroes_staging/bebop/bebop.vmdl",
            [Mesh("bebop_ball", ["bebop_l_arm"], "default_@0_#&body"), Mesh("bebop_gun_base_model", ["bebop_weapon"], "weapon_base_@1_#&gun_base_choice", shown: false), Mesh("bebop_gun_front_model", ["bebop_weapon"], "weapon_front_@1_#&gun_front_choice", shown: false)],
            weapon: ["bebop_ball", "bebop_gun_base_model", "bebop_gun_front_model"]);
        Assert.That(HeroThings.Of(bebop).Single().Parts, Has.Count.EqualTo(3), "nothing else of the gun shows, so the gun itself does");
    }

    [Test]
    public void SomethingHiddenIsOfferedOnlyWhenItHasOneShape()
    {
        Assert.That(Things("hero_nurse", "Nurse Harrow", "models/heroes_wip/nurse/nurse.vmdl", [Mesh("nurse_flask_model", ["nurse_vial"], "default_@3_#&flask", shown: false)], ["nurse_flask_model"]),
            Is.EqualTo(new[] { "flask|Flask|nurse_flask_model" }));
        Assert.That(Things("hero_chessmaster", "Solomon", "models/heroes_wip/chessmaster/chessmaster.vmdl",
            [Mesh("w_board_piece_extra_b", ["chessmaster_pieces_w"], "extra_piece_@2_#&B", shown: false), Mesh("w_board_piece_extra_q", ["chessmaster_pieces_w"], "extra_piece_@3_#&Q", shown: false)],
            ["w_board_piece_extra_b", "w_board_piece_extra_q"]), Is.Empty);
    }

    [Test]
    public void AHeroWithoutAWeaponMeshHasNothingToOffer() =>
        Assert.That(HeroThings.Of(Hero("hero_inferno", "Infernus", "models/heroes_wip/inferno/inferno.vmdl", [Mesh("inferno", ["inferno_body"])])), Is.Empty);

    [Test]
    public void TheIndexGivesBackWhatItWasGiven()
    {
        IReadOnlyList<HeroThing> things = [new("weapon", "Weapon", [new WeaponPart("body", "mina_gun")]), new("umbrella", "Umbrella", [new WeaponPart("umbrella", null)])];
        Assert.That(HeroThings.Restore(HeroThings.Store(things))!.Select(Text), Is.EqualTo(things.Select(Text)));
        Assert.That(HeroThings.Restore(HeroThings.Store([])), Is.Empty, "a hero that carries nothing is not read again");
        Assert.That(HeroThings.Restore(null), Is.Null);
        Assert.That(HeroThings.Restore("{\"Rules\":0,\"Things\":[]}"), Is.Null, "worked out by older rules");
        Assert.That(HeroThings.Restore("not json"), Is.Null);
    }

    [Test]
    public void AThingIsAPropOfItsOwn()
    {
        var gun = PropRules.Carried("hero_haze", "Haze", "models/heroes_staging/haze/haze.vmdl", new HeroThing("weapon", "Weapon", [new WeaponPart("haze_gun_l", null)]), "Censure & Penance");
        Assert.That((gun.Id, gun.Name, gun.Kind), Is.EqualTo(("heroes_staging/haze/haze#weapon", "Haze Weapon", PropKind.Weapons)));
        Assert.That(PropRules.CutOutOf(gun.Id), Is.EqualTo(("heroes_staging/haze/haze", "weapon")));
        Assert.That(PropRules.CutOutOf("heroes_staging/haze/haze"), Is.Null);
        Assert.That(new[] { "haze", "gun", "penance", "held items", "sword" }.Where(w => PropRules.Matches(gun, w)), Is.EqualTo(new[] { "haze", "gun", "penance", "held items" }));

        var book = PropRules.Carried("hero_atlas", "Abrams", "models/heroes_wip/abrams/abrams.vmdl", new HeroThing("book", "Book", [new WeaponPart("book_model", null)]), "Case Closed");
        Assert.That(book.CutOut!.GameName, Is.Null, "the game's name is the weapon's");
        var old = new PropRecord("models/heroes_staging/atlas_detective_v2/book_fx_model.vmdl", PropKind.HeroItems, Owner: new HeroOwner("Abrams", "book"));
        Assert.That(PropRules.Name([old], [book]).Select(static p => p.Name), Is.EquivalentTo(new[] { "Abrams Book", "Abrams Book (atlas detective v2)" }));
    }

    private static string Text(HeroThing thing) => $"{thing.Key}|{thing.Name}|{string.Join(", ", thing.Parts)}";

    private static IEnumerable<string> Things(string id, string name, string model, IReadOnlyList<MeshSummary> meshes, IReadOnlyList<string> held, IReadOnlyList<(string Mesh, string Material)>? named = null) =>
        HeroThings.Of(Hero(id, name, model, meshes, held: held, named: named)).Select(Text);

    private static MeshSummary Mesh(string name, IReadOnlyList<string> materials, string? group = null, bool shown = true) =>
        new(0, name, shown, [.. materials.Select(static m => $"models/materials/{m}.vmat")], group is null ? [] : [group]);

    private static HeroDetail Hero(string id, string name, string model, IReadOnlyList<MeshSummary> meshes, IReadOnlyList<string>? weapon = null, IReadOnlyList<string>? held = null, IReadOnlyList<(string Mesh, string Material)>? named = null)
    {
        var sections = (named ?? []).Select(static n => new SectionScore(0, n.Mesh, n.Material, 100, 0, WeaponConfidence.Medium, [], "")).ToList();
        var found = new WeaponResult([.. (weapon ?? []).Select(WeaponPart.Parse)], [], WeaponConfidence.High, sections, [], "");
        return new HeroDetail(new HeroSummary(id, name, true, model, HeroRules.ReleasedState, false, false, null), 1, [], meshes, [], [], found, [], [], [], [], [.. (held ?? []).Select(WeaponPart.Parse)]);
    }
}
