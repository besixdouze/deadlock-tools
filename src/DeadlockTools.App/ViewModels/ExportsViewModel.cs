using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core;
using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Unity;
using DeadlockTools.Core.Unreal;

namespace DeadlockTools.App.ViewModels;

/// <summary>The packages in the export folder, with open and send.</summary>
public sealed partial class ExportsViewModel : ObservableObject
{
    private readonly AppServices services;

    public ExportsViewModel(AppServices services)
    {
        this.services = services;
        services.Exports.JobFinished += (_, _) => Refresh();
        services.Blender.StateChanged += (_, state) => MainViewModel.Post(() => BlenderConnected = state.Connected);
        services.Unreal.StateChanged += (_, state) => MainViewModel.Post(() => UnrealConnected = state.Connected);
        services.Unity.StateChanged += (_, state) => MainViewModel.Post(() => UnityConnected = state.Connected);
        blenderConnected = services.Blender.State.Connected;
        unrealConnected = services.Unreal.State.Connected;
        unityConnected = services.Unity.State.Connected;
    }

    public ExportQueue Queue => services.Exports;

    public ObservableCollection<ExportedPackageViewModel> Packages { get; } = [];

    [ObservableProperty]
    private string folder = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private int count;

    [ObservableProperty]
    private string? problem;

    [ObservableProperty]
    private bool blenderConnected;

    [ObservableProperty]
    private bool unrealConnected;

    [ObservableProperty]
    private bool unityConnected;

    public bool IsEmpty => Count == 0;

    public void Refresh()
    {
        Folder = services.Settings.ExportFolder;
        Packages.Clear();
        var packages = ExportHistory.Scan(Folder, out var problems);
        foreach (var package in packages)
        {
            Packages.Add(new ExportedPackageViewModel(package));
        }

        Count = Packages.Count;
        Problem = problems.Count == 0 ? null : $"{problems.Count} folder(s) could not be read: {string.Join(" ", problems)}";
    }

    [RelayCommand]
    private void OpenExportFolder()
    {
        Directory.CreateDirectory(Folder);
        Shell.OpenFolder(Folder);
    }

    [RelayCommand]
    private static void Open(ExportedPackageViewModel package) => Shell.OpenFolder(package.Package.Folder);

    [RelayCommand]
    private async Task Send(ExportedPackageViewModel package)
    {
        package.Status = "Sending to Blender";
        try
        {
            var progress = new Progress<string>(step => package.Status = step);
            var answer = await services.Blender.SendAsync(package.Package.ManifestPath, services.Settings.ImportOptions, progress, CancellationToken.None);
            package.Status = answer.Imported ? $"In Blender as \"{answer.Collection}\""
                : answer.NeedsAnswer ? $"Blender is asking: {answer.Error}"
                : $"Not imported: {answer.Error ?? answer.Status}";
        }
        catch (Exception e) when (e is BlenderLinkException or HttpRequestException or IOException)
        {
            package.Status = e.Message;
        }
    }

    [RelayCommand]
    private async Task SendToUnreal(ExportedPackageViewModel package)
    {
        package.Status = "Sending to Unreal Engine";
        try
        {
            var progress = new Progress<string>(step => package.Status = step);
            var answer = await services.Unreal.SendAsync(package.Package.ManifestPath, progress, CancellationToken.None);
            package.Status = answer.Imported ? $"{answer.Describe()}."
                : $"{FailureKinds.Describe(FailureKind.UnrealImport)}: {answer.Error ?? answer.Status}";
        }
        catch (Exception e) when (e is UnrealLinkException or HttpRequestException or IOException)
        {
            package.Status = e.Message;
        }
    }

    [RelayCommand]
    private async Task SendToUnity(ExportedPackageViewModel package)
    {
        package.Status = "Sending to Unity";
        try
        {
            var progress = new Progress<string>(step => package.Status = step);
            var answer = await services.Unity.SendAsync(package.Package.ManifestPath, progress, CancellationToken.None);
            package.Status = answer.Imported ? $"{answer.Describe()}."
                : $"{FailureKinds.Describe(FailureKind.UnityImport)}: {answer.Error ?? answer.Status}";
        }
        catch (Exception e) when (e is UnityLinkException or HttpRequestException or IOException)
        {
            package.Status = e.Message;
        }
    }
}

public sealed partial class ExportedPackageViewModel(ExportedPackage package) : ObservableObject
{
    public ExportedPackage Package => package;

    public string Title => package.HeroName;

    public string Detail => $"{package.ContentText} · build {package.GameBuild} · {package.Bytes / 1024.0 / 1024.0:0.0} MB · {package.Written:g}";

    public string FolderName => Path.GetFileName(package.Folder);

    /// <summary>Only Blender takes maps.</summary>
    public bool ForGameEngines => package.Kind != AssetKind.Map;

    [ObservableProperty]
    private string? status;
}
