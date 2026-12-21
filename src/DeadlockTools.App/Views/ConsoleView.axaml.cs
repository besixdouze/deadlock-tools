using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using DeadlockTools.App.ViewModels;

namespace DeadlockTools.App.Views;

public partial class ConsoleView : UserControl
{
    private ConsoleViewModel? model;

    public ConsoleView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        model = DataContext as ConsoleViewModel;
        if (model is not null)
        {
            model.LinesAdded += OnLinesAdded;
            OnLinesAdded(this, EventArgs.Empty);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (model is not null)
        {
            model.LinesAdded -= OnLinesAdded;
            model = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnLinesAdded(object? sender, EventArgs e)
    {
        if (model?.Follow == true)
        {
            // After layout, so the new lines are measured before the scroll.
            Dispatcher.UIThread.Post(() => Scroller.ScrollToEnd(), DispatcherPriority.Background);
        }
    }
}
