using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using DeadlockTools.App.ViewModels;
using DeadlockTools.App.Viewport;

namespace DeadlockTools.App.Views;

public sealed partial class HeroView : UserControl
{
    private HeroViewModel? model;

    public HeroView()
    {
        InitializeComponent();
        ClipList.SelectionChanged += OnClipSelected;
        ClipList.ContainerPrepared += (_, e) =>
        {
            // Group headings are labels, not choices.
            var heading = e.Container.DataContext is ClipGroupViewModel;
            e.Container.Focusable = !heading;
            e.Container.IsHitTestVisible = !heading;
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (model is not null)
        {
            model.PropertyChanged -= OnModelChanged;
        }

        model = DataContext as HeroViewModel;
        if (model is not null)
        {
            model.PropertyChanged += OnModelChanged;
        }

        ShowViewport();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HeroViewModel.Viewport))
        {
            ShowViewport();
        }
        else if (e.PropertyName == nameof(HeroViewModel.StudioViewport) && ViewportHost.Content is OffscreenViewportControl control)
        {
            control.Transparent = !model!.StudioViewport;
        }
        else if (e.PropertyName == nameof(HeroViewModel.Previewed) && model?.Previewed is { } row && !ReferenceEquals(ClipList.SelectedItem, row))
        {
            ClipList.SelectedItem = row;
            ClipList.ScrollIntoView(row);
        }
    }

    private void ShowViewport()
    {
        ViewportHost.Content = model?.Viewport switch
        {
            null => null,
            { Presentation: DeadlockTools.Viewport.ViewportPresentation.NativeChild } native => new NativeViewportHost(native),
            var offscreen => new OffscreenViewportControl(offscreen) { Transparent = !model.StudioViewport, [AutomationProperties.NameProperty] = "3D preview" },
        };
    }

    private void OnClipSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (model is not null && ClipList.SelectedItem is ClipRowViewModel row && row != model.Previewed)
        {
            model.Previewed = row;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (model is null && DataContext is HeroViewModel hero)
        {
            model = hero;
            model.PropertyChanged += OnModelChanged;
            ShowViewport();
        }
    }

    /// <summary>A closed page lets go of its hero, in case something outside still holds the view.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ViewportHost.Content = null;
        if (model is not null)
        {
            model.PropertyChanged -= OnModelChanged;
            model = null;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || model is null)
        {
            return;
        }

        var typing = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;
        switch (e.Key)
        {
            case Key.F when e.KeyModifiers == KeyModifiers.Control:
                ClipSearchBox.Focus();
                ClipSearchBox.SelectAll();
                break;
            case Key.Space when !typing && model.HasClip:
                model.TogglePlayCommand.Execute(null);
                break;
            case Key.OemComma when !typing:
                model.StepFrameCommand.Execute(-1);
                break;
            case Key.OemPeriod when !typing:
                model.StepFrameCommand.Execute(1);
                break;
            case Key.Home when !typing:
                model.ResetViewCommand.Execute(null);
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
