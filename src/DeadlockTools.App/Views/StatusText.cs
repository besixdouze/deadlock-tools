using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DeadlockTools.App.ViewModels;

namespace DeadlockTools.App.Views;

/// <summary>
/// A state in words with its icon: a check for good, a triangle for warning, a crossed circle for error. Colour
/// never carries the meaning alone.
/// </summary>
public sealed class StatusText : DockPanel
{
    public static readonly StyledProperty<Tone> ToneProperty = AvaloniaProperty.Register<StatusText, Tone>(nameof(Tone));

    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<StatusText, string?>(nameof(Text));

    private readonly IconPath icon = new() { Classes = { "icon" }, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
    private readonly TextBlock text = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    static StatusText()
    {
        ToneProperty.Changed.AddClassHandler<StatusText>((s, _) => s.Update());
        TextProperty.Changed.AddClassHandler<StatusText>((s, _) => s.Update());
    }

    public StatusText()
    {
        icon.Margin = new Thickness(0, 1, 8, 0);
        SetDock(icon, Dock.Left);
        Children.Add(icon);
        Children.Add(text);
        Update();
    }

    public Tone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private void Update()
    {
        text.Text = Text;
        IsVisible = !string.IsNullOrEmpty(Text);
        icon.IconKey = Tone switch
        {
            Tone.Good => "IconCheck",
            Tone.Warning => "IconWarning",
            Tone.Error => "IconError",
            _ => "IconInfo",
        };
        icon.Classes.Set("good", Tone == Tone.Good);
        icon.Classes.Set("warning", Tone == Tone.Warning);
        icon.Classes.Set("error", Tone == Tone.Error);
        icon.Classes.Set("secondary", Tone == Tone.Neutral);
    }
}
