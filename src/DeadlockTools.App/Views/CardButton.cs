using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DeadlockTools.App.ViewModels;

namespace DeadlockTools.App.Views;

/// <summary>A card: a button that tells its <see cref="ICard"/> when it comes on screen and when it leaves.</summary>
public sealed class CardButton : Button
{
    private ICard? shown;

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Show(this.IsAttachedToVisualTree() ? DataContext as ICard : null);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Show(DataContext as ICard);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Show(null);
    }

    private void Show(ICard? card)
    {
        if (ReferenceEquals(card, shown))
        {
            return;
        }

        shown?.Hidden();
        shown = card;
        shown?.Shown();
    }

    /// <summary>Shows a card in a button that showed another one, or the same one before it went off screen.</summary>
    public void Use(ICard card)
    {
        DataContext = card;
        Show(card);
    }

    /// <summary>The button stays, out of sight, until it is used for another card.</summary>
    public void Rest() => Show(null);
}
