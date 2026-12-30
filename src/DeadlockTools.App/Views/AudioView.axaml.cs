using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DeadlockTools.App.ViewModels;

namespace DeadlockTools.App.Views;

public sealed partial class AudioView : UserControl
{
    private AudioViewModel? model;

    public AudioView()
    {
        InitializeComponent();
        SpeakerList.ContainerPrepared += (_, e) =>
        {
            SetChoice(e.Container, SpeakerList.Items[e.Index] is SpeakerViewModel);
            (SpeakerList.Items[e.Index] as SpeakerViewModel)?.Card?.Shown();
        };
        LineList.ContainerPrepared += (_, e) =>
        {
            var item = LineList.Items[e.Index];
            SetChoice(e.Container, item is SoundRowViewModel);
            // A conversation's heading has a button in it.
            e.Container.IsHitTestVisible = item is not SoundHeading;
        };
        LineList.Tapped += (_, e) =>
        {
            if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
                && source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is SoundRowViewModel row)
            {
                model?.Play(row);
            }
        };
        // Before the list takes Space and Enter for choosing.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    /// <summary>Headings are labels, not choices.</summary>
    private static void SetChoice(Control container, bool choice)
    {
        container.Focusable = choice;
        container.IsHitTestVisible = choice;
        container.Classes.Set("heading", !choice);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Follow(DataContext as AudioViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(DataContext as AudioViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Follow(null);
    }

    private void Follow(AudioViewModel? next)
    {
        if (model is not null)
        {
            model.PropertyChanged -= OnModelChanged;
        }

        model = next;
        if (model is not null)
        {
            model.PropertyChanged += OnModelChanged;
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AudioViewModel.Rows) && LineList.Scroll is { } scroll)
        {
            // Another list starts at its top.
            scroll.Offset = default;
        }
        else if (e.PropertyName == nameof(AudioViewModel.Now) && model?.Now is { } row && LineList.Items.Contains(row))
        {
            // The next line of a conversation may be below the edge.
            LineList.ScrollIntoView(row);
        }
        else if (e.PropertyName == nameof(AudioViewModel.Speaker) && model?.Speaker is { } speaker)
        {
            SpeakerList.ScrollIntoView(speaker);
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (model is null)
        {
            return;
        }

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && SearchBox.IsFocused && LineList.Items.OfType<SoundRowViewModel>().FirstOrDefault() is { } first)
        {
            LineList.SelectedItem = first;
            LineList.ScrollIntoView(first);
            LineList.UpdateLayout();
            LineList.ContainerFromItem(first)?.Focus(NavigationMethod.Directional);
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space && e.KeyModifiers == KeyModifiers.None && (focused as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } item)
        {
            if (item.DataContext is SoundRowViewModel row && focused is not Button)
            {
                model.Play(row);
                e.Handled = true;
            }
            else if (e.Key == Key.Space && item.DataContext is SpeakerViewModel && model.HasNow)
            {
                model.TogglePlay();
                e.Handled = true;
            }
        }
    }
}
