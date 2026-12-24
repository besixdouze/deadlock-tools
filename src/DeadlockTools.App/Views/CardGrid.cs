using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DeadlockTools.App.ViewModels;

namespace DeadlockTools.App.Views;

/// <summary>
/// What the pages of cards share: cards that always fill the row, arrow keys between them, and the search box one key
/// away (Ctrl+F, and up from the first row). The page's data context is an <see cref="ICardPage"/>.
/// </summary>
internal sealed class CardGrid
{
    /// <summary>A window wide enough for this many cards at their smallest starts to grow them.</summary>
    private const int CardsAcrossWideWindow = 10;

    private readonly UserControl view;
    private readonly ItemsControl rows;
    private readonly TextBox search;
    private readonly string imageHeightToken;

    /// <param name="imageHeightToken">The token with a card's height at the width <c>CardWidth</c>.</param>
    public CardGrid(UserControl view, ItemsControl rows, TextBox search, string imageHeightToken)
    {
        this.view = view;
        this.rows = rows;
        this.search = search;
        this.imageHeightToken = imageHeightToken;
        rows.SizeChanged += (_, e) => UpdateColumns(e.NewSize.Width);
        view.AddHandler(InputElement.KeyDownEvent, OnArrowKey, RoutingStrategies.Tunnel);
        view.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Bubble);
    }

    private ICardPage? Page => view.DataContext as ICardPage;

    private void UpdateColumns(double width)
    {
        double Token(string key) => view.TryFindResource(key, out var value) && value is double number ? number : throw new KeyNotFoundException(key);
        var spacing = Token("CardSpacing");
        // The scroll viewer's right padding and the scroll bar take 24 + 16.
        var room = Math.Max(1, width - 40);
        // A wide window gets bigger cards as well as more of them, and the cards always fill the row.
        var wanted = Math.Clamp(room / CardsAcrossWideWindow, Token("CardWidth"), Token("CardMaxWidth"));
        var columns = Math.Max(1, (int)Math.Floor((room + spacing) / (wanted + spacing)));
        var card = Math.Floor((room - ((columns - 1) * spacing)) / columns);
        Page?.SetCards(columns, card, Math.Round(card * Token(imageHeightToken) / Token("CardWidth")));
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            search.Focus();
            search.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && search.IsFocused)
        {
            FocusCard(NextRow(-1, 1), 0);
            e.Handled = true;
        }
    }

    /// <summary>Arrow keys move between cards as in a grid; Enter or Space opens one.</summary>
    private void OnArrowKey(object? sender, KeyEventArgs e)
    {
        if (Page is not { } page || e.Source is not Visual source || source.FindAncestorOfType<CardButton>(includeSelf: true) is not { DataContext: ICard card })
        {
            return;
        }

        var index = -1;
        for (var i = 0; i < page.CardRows.Count && index < 0; i++)
        {
            index = page.CardRows[i] is ICardRow r && r.Cards.Contains(card) ? i : -1;
        }

        if (index < 0)
        {
            return;
        }

        var cards = ((ICardRow)page.CardRows[index]).Cards;
        var column = cards.ToList().IndexOf(card);
        (int? Row, int Column)? target = e.Key switch
        {
            Key.Left => column > 0 ? (index, column - 1) : (NextRow(index, -1), int.MaxValue),
            Key.Right => column < cards.Count - 1 ? (index, column + 1) : (NextRow(index, 1), 0),
            Key.Up => (NextRow(index, -1), column),
            Key.Down => (NextRow(index, 1), column),
            _ => null,
        };

        if (e.Key == Key.Up && target is { Row: null })
        {
            search.Focus();
            e.Handled = true;
        }
        else if (target is { Row: { } row } to)
        {
            FocusCard(row, to.Column);
            e.Handled = true;
        }
    }

    /// <summary>The nearest row of cards from <paramref name="from"/>, past any heading; null at the end.</summary>
    private int? NextRow(int from, int step)
    {
        var all = Page?.CardRows ?? [];
        for (var i = from + step; i >= 0 && i < all.Count; i += step)
        {
            if (all[i] is ICardRow)
            {
                return i;
            }
        }

        return null;
    }

    private void FocusCard(int? rowIndex, int column)
    {
        if (rowIndex is not { } index)
        {
            return;
        }

        rows.ScrollIntoView(index);
        // The row's container exists once it has been scrolled into view and laid out.
        rows.UpdateLayout();
        if (rows.ContainerFromIndex(index) is not { } container)
        {
            return;
        }

        var cards = container.GetVisualDescendants().OfType<CardButton>().ToList();
        if (cards.Count > 0)
        {
            cards[Math.Min(column, cards.Count - 1)].Focus(NavigationMethod.Directional);
        }
    }
}
