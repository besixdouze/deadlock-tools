using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DeadlockTools.App.Services;
using DeadlockTools.App.ViewModels;
using DeadlockTools.App.Views;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App;

public sealed class App : Application
{
    private AppServices? services;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Theme.Motion.AddHoverFades(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
            var mode = args.SkipWhile(static a => a != "--viewport").Skip(1).FirstOrDefault();
            services = new AppServices(string.Equals(mode, "native", StringComparison.OrdinalIgnoreCase)
                ? DeadlockTools.Viewport.ViewportPresentation.NativeChild
                : DeadlockTools.Viewport.ViewportPresentation.Offscreen);
            var main = new MainViewModel(services);
            var window = new MainWindow { DataContext = main };
            ResponsivenessMonitor? monitor = null;
            window.Opened += (_, _) =>
            {
                var uiLogger = services.Loggers.CreateLogger("ui");
                uiLogger.LogInformation("Window open {Seconds:0.00} s after the process started",
                    (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds);
                // Measured from the first paint: start-up before it is reported above, not as a stall.
                Avalonia.Threading.Dispatcher.UIThread.Post(() => monitor = new ResponsivenessMonitor(uiLogger), Avalonia.Threading.DispatcherPriority.Background);
            };
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) =>
            {
                monitor?.Dispose();
                main.Dispose();
                services.Dispose();
            };
            _ = main.StartAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
