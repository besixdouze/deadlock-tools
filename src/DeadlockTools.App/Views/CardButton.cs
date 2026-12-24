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
}
