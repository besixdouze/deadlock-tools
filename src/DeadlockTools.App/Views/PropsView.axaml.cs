using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeadlockTools.App.ViewModels;

namespace DeadlockTools.App.Views;

public sealed partial class PropsView : UserControl
{
    private ScrollViewer? scroller;

    public PropsView()
    {
        InitializeComponent();
        _ = new CardGrid(this, RowList, SearchBox, "PropCardHeight");
    }

    /// <summary>Coming back from a prop shows the same place in the list, which is thousands of cards long.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() =>
        {
            scroller = RowList.FindDescendantOfType<ScrollViewer>();
            if (scroller is null || DataContext is not PropsViewModel model)
            {
                return;
            }

            scroller.Offset = new Vector(0, model.ScrollOffset);
            scroller.ScrollChanged += OnScrolled;
            model.PropertyChanged += OnModelChanged;
        }, DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (scroller is not null)
        {
            scroller.ScrollChanged -= OnScrolled;
            scroller = null;
        }

        if (DataContext is PropsViewModel model)
        {
            model.PropertyChanged -= OnModelChanged;
        }
    }

    private void OnScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (DataContext is PropsViewModel model && scroller is not null)
        {
            model.ScrollOffset = scroller.Offset.Y;
        }
    }

    /// <summary>Another search or kind is another list: it starts at the top.</summary>
    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PropsViewModel.Rows) && scroller is not null && sender is PropsViewModel { ScrollOffset: 0 })
        {
            scroller.Offset = default;
        }
    }
}
