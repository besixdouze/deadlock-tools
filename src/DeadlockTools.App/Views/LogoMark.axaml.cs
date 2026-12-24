using Avalonia.Controls;
using Avalonia.Platform;

namespace DeadlockTools.App.Views;

public sealed partial class LogoMark : UserControl
{
    private static readonly Uri IconAddress = new($"avares://{typeof(LogoMark).Assembly.GetName().Name}/Assets/deadlock-tools.ico");

    public LogoMark() => InitializeComponent();

    /// <summary>The window's title-bar and taskbar icon: the same file as the program's, with a drawing for each size.</summary>
    public static WindowIcon CreateWindowIcon()
    {
        using var file = AssetLoader.Open(IconAddress);
        return new WindowIcon(file);
    }
}
