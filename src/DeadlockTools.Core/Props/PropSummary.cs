namespace DeadlockTools.Core.Props;

/// <summary>The groups the Props page shows, in display order.</summary>
public enum PropKind
{
    /// <summary>The neutral creatures players farm, Sinner's Sacrifice included.</summary>
    Creatures,

    /// <summary>Troopers, guardians, walkers, patrons, shrines and the mid boss.</summary>
    TroopersAndBosses,

    /// <summary>What heroes throw, summon, build and hold, and hero models no hero uses any more.</summary>
    HeroItems,

    /// <summary>Crates, vases, jars and other things that break and drop something.</summary>
    Breakables,

    Pickups,

    /// <summary>Everything else the game's unit and item lists name: summons, hideout animals, parade balloons.</summary>
    Other,

    /// <summary>Models no list names: furniture, vehicles, street props, plants.</summary>
    Scenery,

    /// <summary>The pieces the map's buildings are made of.</summary>
    Buildings,
}

/// <summary>One model the app offers besides the heroes.</summary>
/// <param name="Id">The model path without <c>models/</c> and its extension, e.g. <c>props_gameplay/sinners_sacrifice/sinners_sacrifice</c>.</param>
/// <param name="Name">Unique in the list. The game's English name when it has one, else the model's file name made readable.</param>
/// <param name="NameIsOfficial">True when the name comes from the game's localization file.</param>
public sealed record PropSummary(string Id, string Name, bool NameIsOfficial, string ModelPath, PropKind Kind);

/// <summary>A model as the game's files name it, before it has a display name.</summary>
/// <param name="OfficialName">The localized unit name, e.g. <c>Barrel Mimic II</c>, or null.</param>
/// <param name="Owner">The hero the file is named after, or null.</param>
public sealed record PropRecord(string ModelPath, PropKind Kind, string? OfficialName = null, HeroOwner? Owner = null);
