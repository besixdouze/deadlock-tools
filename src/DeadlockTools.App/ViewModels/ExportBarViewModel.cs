using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;

namespace DeadlockTools.App.ViewModels;

/// <summary>The slim bar along the bottom: the current export, and the queue when expanded.</summary>
public sealed partial class ExportBarViewModel : ObservableObject, IDisposable
{
    private readonly AppServices services;
    private readonly MainViewModel main;

    public ExportBarViewModel(AppServices services, MainViewModel main)
    {
        this.services = services;
        this.main = main;
        services.Exports.Jobs.CollectionChanged += OnJobsChanged;
    }

    public ExportQueue Queue => services.Exports;

    [ObservableProperty]
    private bool expanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Visible))]
    private ExportJob? current;

    [ObservableProperty]
    private string summary = "";

    public bool Visible => Current is not null;

    private void OnJobsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var job in e.NewItems?.OfType<ExportJob>() ?? [])
        {
            job.PropertyChanged += OnJobChanged;
        }

        Update();
    }

    private void OnJobChanged(object? sender, PropertyChangedEventArgs e) => Update();

    private void Update()
    {
        var jobs = services.Exports.Jobs;
        // The running job, else the next queued, else the latest finished.
        Current = jobs.FirstOrDefault(static j => j.IsActive)
            ?? jobs.LastOrDefault(static j => j.State == ExportJobState.Queued)
            ?? jobs.FirstOrDefault();
        var waiting = jobs.Count(static j => j.State == ExportJobState.Queued);
        var failed = jobs.Count(static j => j.State == ExportJobState.Failed);
        Summary = string.Join(", ", new[]
        {
            waiting > 0 ? $"{waiting} queued" : null,
            failed > 0 ? $"{failed} failed" : null,
            $"{jobs.Count} this session",
        }.OfType<string>());
    }

    [RelayCommand]
    private void Toggle() => Expanded = !Expanded;

    [RelayCommand]
    private static void Cancel(ExportJob job) => job.Cancel();

    [RelayCommand]
    private void Retry(ExportJob job) => services.Exports.Retry(job);

    [RelayCommand]
    private static void OpenFolder(ExportJob job)
    {
        if (job.Result is { } result)
        {
            Shell.OpenFolder(result.PackageFolder);
        }
    }

    [RelayCommand]
    private Task SendAgain(ExportJob job) => services.Exports.SendAgainAsync(job, services.Settings.ImportOptions);

    [RelayCommand]
    private static Task CopyReport(ExportJob job) => ClipboardService.SetTextAsync(job.Report ?? job.Message ?? job.Step);

    [RelayCommand]
    private void ShowAll()
    {
        Expanded = false;
        main.ShowPage(main.Exports);
    }

    public void Dispose()
    {
        services.Exports.Jobs.CollectionChanged -= OnJobsChanged;
    }
}
