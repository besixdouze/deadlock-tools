using Avalonia;

namespace DeadlockTools.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // First, before anything else: when the installer or updater starts the app to run its install, update or
        // uninstall steps, Velopack handles them here and exits. An ordinary start returns at once.
        Velopack.VelopackApp.Build().Run();
        DeadlockTools.Viewport.HeroViewport.InitializeOnMainThread();
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .ConfigureFonts(Services.BundledFonts.Register)
            .LogToTrace();
}
