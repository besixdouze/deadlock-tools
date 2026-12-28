using System.Numerics;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Weapons;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>
/// A synthetic hero of 100 units: in the A pose a book, a bag and the gun lie at the feet, in the stance the hero holds
/// them. The names are invented; nothing here comes from game files.
/// </summary>
public class HeldItemsTests
{
    private const int Feet = 0, Pelvis = 1, Head = 2, Hand = 3, Book = 4, Bag = 5, Gun = 6;

    private static readonly Vector3[] APose =
        [new(0, 0, 0), new(0, 0, 50), new(0, 0, 100), new(0, 40, 70), new(20, 0, 5), new(20, 10, 10), new(20, 20, 5)];

    // The hero crouches by 10 and raises the hand.
    private static readonly Vector3[] Stance =
        [new(0, 0, 0), new(0, 0, 40), new(0, 0, 90), new(20, 10, 75), new(20, 10, 60), new(-10, 0, 45), new(20, -10, 65)];

    private static readonly WeaponPart[] Weapon = [new("gun", null)];

    private static SectionWeights Section(string material, params (int Bone, double Weight)[] weights) =>
        new(material, 100, weights.ToDictionary(static w => w.Bone, static w => w.Weight));

    private static readonly MeshWeights[] Meshes =
    [
        new(0, "body", [Section("skin", (Feet, 200), (Pelvis, 500), (Head, 300)), Section("glove", (Hand, 50)), Section("bag", (Bag, 80))], []),
        new(1, "book", [Section("cover", (Book, 40)), Section("pages", (Book, 40))], []),
        new(2, "gun", [Section("steel", (Gun, 90))], []),
        new(3, "smoke", [Section("smoke")], []),
    ];

    private static List<WeaponPart> Find(MeshWeights[] meshes, Vector3[] stance, IReadOnlyList<string>? parts = null) =>
        HeldItems.Find(meshes, Weapon, HeldItems.Rises(meshes, APose, stance), parts);

    [Test]
    public void WhatClimbsFromTheFeetIntoTheHandsIsHeld() =>
        Assert.That(Find(Meshes, Stance), Is.EqualTo(new WeaponPart[] { new("body", "bag"), new("book", null) }),
            "the bag's section of the body and the whole book, but not the gun, the glove or a mesh without weights");

    [Test]
    public void NothingIsHeldWhenOnlyTheWholeHeroMoves()
    {
        Assert.That(Find(Meshes, APose), Is.Empty);
        Assert.That(Find(Meshes, [.. APose.Select(static p => p + new Vector3(0, 0, 60))]), Is.Empty, "a hero who floats lifts everything");
    }

    [Test]
    public void AModelWithoutBonesHoldsNothing()
    {
        Assert.That(HeldItems.Rises([Meshes[3]], APose, Stance), Is.Empty);
        Assert.That(HeldItems.Rises(Meshes, [], []), Is.Empty);
    }

    [Test]
    public void OverridesDecideWhenTheyNameThem()
    {
        Assert.That(Find(Meshes, Stance, []), Is.Empty);
        Assert.That(Find(Meshes, APose, ["body:bag", "book"]), Is.EqualTo(new WeaponPart[] { new("body", "bag"), new("book", null) }));

        const string file = """{ "schema": 1, "last_tested_build": 6965, "heroes": { "hero_x": { "held_items": ["ITEM"] } } }""";
        Assert.That(OverridesFile.Parse(file.Replace("ITEM", "body:bag", StringComparison.Ordinal)).For("hero_x")!.HeldItems, Is.EqualTo(new[] { "body:bag" }));
        Assert.That(() => OverridesFile.Parse(file.Replace("ITEM", "a/b", StringComparison.Ordinal)), Throws.TypeOf<InvalidDataException>().With.Message.Contains("held_items"));
    }
}
