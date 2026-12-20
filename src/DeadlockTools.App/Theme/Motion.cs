using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace DeadlockTools.App.Theme;

/// <summary>
/// Fades between 120 and 180 ms, and none at all when Windows is set to reduce motion (Settings, Accessibility,
/// Visual effects, Animation effects off).
/// </summary>
public static partial class Motion
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    /// <summary>Read once at start-up, like most Windows apps do.</summary>
    public static bool Reduced { get; } = ReadReduced();

    public static TimeSpan Fast => Reduced ? TimeSpan.Zero : (TimeSpan)Application.Current!.FindResource("FadeFast")!;

    public static TimeSpan Slow => Reduced ? TimeSpan.Zero : (TimeSpan)Application.Current!.FindResource("FadeSlow")!;

    /// <summary>The cross-fade between pages, or none.</summary>
    public static IPageTransition? PageTransition() => Reduced ? null : new CrossFade(Slow);

    /// <summary>Gives buttons and list items a fade on hover and press, unless motion is reduced.</summary>
    public static void AddHoverFades(Application app)
    {
        if (Reduced)
        {
            return;
        }

        var transitions = new Transitions { new BrushTransition { Property = Avalonia.Controls.Presenters.ContentPresenter.BackgroundProperty, Duration = Fast } };
        foreach (var type in new[] { typeof(Button), typeof(Avalonia.Controls.Primitives.ToggleButton), typeof(ListBoxItem) })
        {
            var style = new Style(x => Selectors.OfType(x, type).Template().OfType<Avalonia.Controls.Presenters.ContentPresenter>());
            style.Setters.Add(new Setter(Animatable.TransitionsProperty, transitions));
            app.Styles.Add(style);
        }
    }

    private static bool ReadReduced()
    {
        try
        {
            return SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var enabled, 0) && !enabled;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);
}
