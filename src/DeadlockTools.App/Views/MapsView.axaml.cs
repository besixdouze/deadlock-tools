using Avalonia;
using Avalonia.Controls;
using DeadlockTools.App.ViewModels;

namespace DeadlockTools.App.Views;

public partial class MapsView : UserControl
{
    public MapsView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as MapsViewModel)?.Shown();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as MapsViewModel)?.Hidden();
        base.OnDetachedFromVisualTree(e);
    }
}
