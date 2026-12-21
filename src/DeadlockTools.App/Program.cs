using Avalonia;

namespace DeadlockTools.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        DeadlockTools.Viewport.HeroViewport.InitializeOnMainThread();
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .ConfigureFonts(Services.BundledFonts.Register)
            .LogToTrace();
}
