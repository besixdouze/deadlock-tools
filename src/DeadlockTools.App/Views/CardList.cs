using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using DeadlockTools.App.ViewModels;

namespace DeadlockTools.App.Views;

/// <summary>
/// A virtualised list of <see cref="ICardRow"/>s, with headings between them. A row that leaves the screen keeps its
/// cards and gets other ones to show: building thousands of cards anew is what makes a long list stutter.
/// </summary>
public sealed class CardList : ItemsControl
{
    public static readonly StyledProperty<IDataTemplate?> CardTemplateProperty = AvaloniaProperty.Register<CardList, IDataTemplate?>(nameof(CardTemplate));

    public static readonly StyledProperty<double> CardSpacingProperty = AvaloniaProperty.Register<CardList, double>(nameof(CardSpacing));

    public static readonly StyledProperty<Thickness> RowMarginProperty = AvaloniaProperty.Register<CardList, Thickness>(nameof(RowMargin));

    /// <summary>One card. Its root is a <see cref="CardButton"/>.</summary>
    public IDataTemplate? CardTemplate
    {
        get => GetValue(CardTemplateProperty);
        set => SetValue(CardTemplateProperty, value);
    }

    public double CardSpacing
    {
        get => GetValue(CardSpacingProperty);
        set => SetValue(CardSpacingProperty, value);
    }

    public Thickness RowMargin
    {
        get => GetValue(RowMarginProperty);
        set => SetValue(RowMarginProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ItemsControl);

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        if (item is ICardRow)
        {
            recycleKey = typeof(CardRow);
            return true;
        }

        return base.NeedsContainerOverride(item, index, out recycleKey);
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        item is ICardRow
            ? new CardRow(CardTemplate ?? throw new InvalidOperationException($"{nameof(CardList)} needs a {nameof(CardTemplate)}.")) { Spacing = CardSpacing, Margin = RowMargin }
            : base.CreateContainerForItemOverride(item, index, recycleKey);

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        if (container is CardRow row && item is ICardRow { Cards: var cards })
        {
            row.Show(cards);
        }
        else
        {
            base.PrepareContainerForItemOverride(container, item, index);
        }
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        if (container is CardRow row)
        {
            row.Rest();
        }
        else
        {
            base.ClearContainerForItemOverride(container);
        }
    }

    /// <summary>One row: as many card controls as it has ever needed, side by side.</summary>
    private sealed class CardRow : StackPanel
    {
        private readonly IDataTemplate template;
        private readonly Stack<CardButton> spare = new();

        public CardRow(IDataTemplate template)
        {
            this.template = template;
            Orientation = Avalonia.Layout.Orientation.Horizontal;
        }

        public void Show(IReadOnlyList<ICard> cards)
        {
            while (Children.Count > cards.Count)
            {
                spare.Push((CardButton)Children[^1]);
                Children.RemoveAt(Children.Count - 1);
            }

            for (var i = 0; i < cards.Count; i++)
            {
                if (i < Children.Count)
                {
                    ((CardButton)Children[i]).Use(cards[i]);
                    continue;
                }

                var button = spare.Count > 0 ? spare.Pop() : (CardButton)template.Build(cards[i])!;
                button.DataContext = cards[i];
                Children.Add(button);
            }
        }

        /// <summary>The row is off screen: its cards let go of their pictures.</summary>
        public void Rest()
        {
            foreach (var button in Children.OfType<CardButton>())
            {
                button.Rest();
            }
        }
    }
}
