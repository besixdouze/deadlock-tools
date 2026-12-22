using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DeadlockTools.App.ViewModels;

namespace DeadlockTools.App.Views;

public sealed partial class CharactersView : UserControl
{

    public CharactersView()
    {
        InitializeComponent();
        RowList.SizeChanged += (_, e) => UpdateColumns(e.NewSize.Width);
        AddHandler(KeyDownEvent, OnArrowKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private CharactersViewModel? Model => DataContext as CharactersViewModel;

    private void UpdateColumns(double width)
    {
        double Token(string key) => this.TryFindResource(key, out var value) && value is double number ? number : throw new KeyNotFoundException(key);
        var spacing = Token("CardSpacing");
        // The scroll viewer's right padding and the scroll bar take 24 + 16.
        var room = Math.Max(1, width - 40);
        // A wide window gets bigger cards as well as more of them, and the cards always fill the row.
        var wanted = Math.Clamp(room / CardsAcrossWideWindow, Token("CardWidth"), Token("CardMaxWidth"));
        var columns = Math.Max(1, (int)Math.Floor((room + spacing) / (wanted + spacing)));
        var card = Math.Floor((room - ((columns - 1) * spacing)) / columns);
        Model?.SetCards(columns, card, Math.Round(card * Token("CardImageHeight") / Token("CardWidth")));
    }

    /// <summary>A window wide enough for this many cards at their smallest starts to grow them.</summary>
    private const int CardsAcrossWideWindow = 10;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && SearchBox.IsFocused)
        {
            FocusCard(0, 0);
            e.Handled = true;
        }
    }

    /// <summary>Arrow keys move between cards as in a grid; Enter or Space opens the hero.</summary>
    private void OnArrowKey(object? sender, KeyEventArgs e)
    {
        if (Model is not { } model || e.Source is not Visual source || source.FindAncestorOfType<HeroCard>(includeSelf: true) is not { DataContext: HeroCardViewModel card })
        {
            return;
        }

        var row = model.Rows.Select((r, i) => (r, i)).FirstOrDefault(x => x.r.Cards.Contains(card));
        if (row.r is null)
        {
            return;
        }

        var column = row.r.Cards.ToList().IndexOf(card);
        (int r, int c)? target = e.Key switch
        {
            Key.Left => column > 0 ? (row.i, column - 1) : row.i > 0 ? (row.i - 1, int.MaxValue) : null,
            Key.Right => column < row.r.Cards.Count - 1 ? (row.i, column + 1) : row.i < model.Rows.Count - 1 ? (row.i + 1, 0) : null,
            Key.Up => row.i > 0 ? (row.i - 1, column) : null,
            Key.Down => row.i < model.Rows.Count - 1 ? (row.i + 1, column) : null,
            _ => null,
        };

        if (e.Key == Key.Up && row.i == 0)
        {
            SearchBox.Focus();
            e.Handled = true;
        }
        else if (target is { } t)
        {
            FocusCard(t.r, t.c);
            e.Handled = true;
        }
    }

    private void FocusCard(int rowIndex, int column)
    {
        if (Model is not { } model || rowIndex >= model.Rows.Count)
        {
            return;
        }

        RowList.ScrollIntoView(rowIndex);
        // The row's container exists once it has been scrolled into view and laid out.
        RowList.UpdateLayout();
        if (RowList.ContainerFromIndex(rowIndex) is not { } container)
        {
            return;
        }

        var cards = container.GetVisualDescendants().OfType<HeroCard>().ToList();
        if (cards.Count > 0)
        {
            cards[Math.Min(column, cards.Count - 1)].Focus(NavigationMethod.Directional);
        }
    }
}

/// <summary>A hero's card: a button that asks for its portrait when it is on screen.</summary>
public sealed class HeroCard : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree())
        {
            (DataContext as HeroCardViewModel)?.EnsurePortrait();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as HeroCardViewModel)?.EnsurePortrait();
    }
}
