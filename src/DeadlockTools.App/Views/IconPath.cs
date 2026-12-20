using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace DeadlockTools.App.Views;

/// <summary>A <see cref="Avalonia.Controls.Shapes.Path"/> whose geometry is named by an Icons.axaml key, for icons chosen by data.</summary>
public sealed class IconPath : Avalonia.Controls.Shapes.Path
{
    public static readonly StyledProperty<string?> IconKeyProperty = AvaloniaProperty.Register<IconPath, string?>(nameof(IconKey));

    static IconPath()
    {
        IconKeyProperty.Changed.AddClassHandler<IconPath>((path, _) => path.Update());
    }

    public string? IconKey
    {
        get => GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(Avalonia.Controls.Shapes.Path);

    private void Update()
    {
        Data = IconKey is not null && this.TryFindResource(IconKey, out var value) && value is Geometry geometry ? geometry : null;
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Update();
    }
}
