using Avalonia;
using Avalonia.Controls;

namespace DeadlockTools.App.Views;

/// <summary>
/// One setting: its name and a line about it on the left, the control on the right. Used by every page that lists
/// settings, folders or actions. The look is in Theme/Controls.axaml and Theme/Styles.axaml.
/// </summary>
public sealed class SettingRow : ContentControl
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<SettingRow, string?>(nameof(Title));

    public static readonly StyledProperty<string?> DescriptionProperty = AvaloniaProperty.Register<SettingRow, string?>(nameof(Description));

    public static readonly StyledProperty<string?> PathProperty = AvaloniaProperty.Register<SettingRow, string?>(nameof(Path));

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>A folder or file the setting is about, under the description; it can be selected and copied.</summary>
    public string? Path
    {
        get => GetValue(PathProperty);
        set => SetValue(PathProperty, value);
    }
}
