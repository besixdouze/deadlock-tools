namespace DeadlockTools.App.ViewModels;

/// <summary>What a card shows. It loads its picture while it is on screen.</summary>
public interface ICard
{
    void Shown();

    void Hidden();
}

/// <summary>One row of cards in a page's list.</summary>
public interface ICardRow
{
    IReadOnlyList<ICard> Cards { get; }
}

/// <summary>A page that shows cards in rows: a virtualised list, so only the rows on screen exist.</summary>
public interface ICardPage
{
    /// <summary>The list, from the top: <see cref="ICardRow"/>s, and headings between them.</summary>
    IReadOnlyList<object> CardRows { get; }

    /// <summary>Called by the view when its width changes: how many cards a row holds, and their size.</summary>
    void SetCards(int columns, double width, double height);
}
