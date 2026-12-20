using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace DeadlockTools.App.Views;

public sealed partial class LogoMark : UserControl
{
    public LogoMark() => InitializeComponent();

    /// <summary>
    /// The window's title-bar and taskbar icon: the placeholder as a filled tile, because a dashed outline vanishes
    /// at 16 pixels. Colours come from the theme (DimColor, LabelColor); replace this with the real logo when it comes.
    /// </summary>
    public static WindowIcon CreateWindowIcon()
    {
        const int size = 64;
        var app = Application.Current!;
        var fill = new SolidColorBrush(app.FindResource("DimColor") is Color dim ? dim : Colors.Gray);
        var edge = new Pen(new SolidColorBrush(app.FindResource("LabelColor") is Color label ? label : Colors.LightGray), 4);
        using var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.DrawRectangle(fill, edge, new Rect(4, 4, size - 8, size - 8), 12, 12);
        }

        using var png = new MemoryStream();
        bitmap.Save(png, new PngBitmapEncoderOptions());
        png.Position = 0;
        return new WindowIcon(png);
    }
}
