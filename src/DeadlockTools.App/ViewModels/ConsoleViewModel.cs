using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Logging;
using DeadlockTools.App.Services;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.ViewModels;

/// <summary>The app's log as it is written: every line since start (up to <see cref="LogBuffer.Capacity"/>).</summary>
public sealed partial class ConsoleViewModel : ObservableObject, IDisposable
{
    private readonly AppServices services;
    private readonly DispatcherTimer timer;
    private readonly List<LogEntry> all = [];
    private long last;

    public ConsoleViewModel(AppServices services)
    {
        this.services = services;
        Pull();
        // New lines arrive from any thread; the page takes them in batches, a few times a second.
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => Pull());
        timer.Start();
    }

    /// <summary>The lines shown, oldest first.</summary>
    public ObservableCollection<LogEntry> Lines { get; } = [];

    /// <summary>Raised after lines were added, so the view can follow the newest.</summary>
    public event EventHandler? LinesAdded;

    [ObservableProperty]
    private bool warningsOnly;

    [ObservableProperty]
    private bool follow = true;

    public string Summary
    {
        get
        {
            var warnings = all.Count(static e => e.Level == LogLevel.Warning);
            var errors = all.Count(static e => e.Level >= LogLevel.Error);
            return $"{all.Count} lines since the app started · {warnings} warning{(warnings == 1 ? "" : "s")} · {errors} error{(errors == 1 ? "" : "s")}";
        }
    }

    partial void OnWarningsOnlyChanged(bool value)
    {
        Lines.Clear();
        foreach (var entry in all.Where(Shows))
        {
            Lines.Add(entry);
        }

        LinesAdded?.Invoke(this, EventArgs.Empty);
    }

    private bool Shows(LogEntry entry) => !WarningsOnly || entry.Level >= LogLevel.Warning;

    private void Pull()
    {
        var fresh = services.Log.Since(last);
        if (fresh.Count == 0)
        {
            return;
        }

        last = fresh[^1].Number;
        all.AddRange(fresh);
        foreach (var entry in fresh.Where(Shows))
        {
            Lines.Add(entry);
        }

        var drop = all.Count - LogBuffer.Capacity;
        if (drop > 0)
        {
            var oldest = all[drop - 1].Number;
            all.RemoveRange(0, drop);
            while (Lines.Count > 0 && Lines[0].Number <= oldest)
            {
                Lines.RemoveAt(0);
            }
        }

        OnPropertyChanged(nameof(Summary));
        LinesAdded?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenLogFile()
    {
        if (File.Exists(services.LogFile.CurrentFile))
        {
            Shell.ShowFile(services.LogFile.CurrentFile);
        }
        else
        {
            Shell.OpenFolder(services.LogsFolder);
        }
    }

    [RelayCommand]
    private void OpenLogsFolder() => Shell.OpenFolder(services.LogsFolder);

    [RelayCommand]
    private Task Copy() => ClipboardService.SetTextAsync(string.Join(Environment.NewLine,
        Lines.Select(static e => $"{e.TimeText} {e.LevelText,-5} {e.Category}: {e.Message}")));

    public void Dispose() => timer.Stop();
}
