using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core.Unity;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.ViewModels;

/// <summary>The Unity package's connection, the project it goes into, and installing it. Used on the Plugins page.</summary>
public sealed partial class UnityPanelViewModel : ObservableObject
{
    private readonly AppServices services;
    private EditorState state = EditorState.Unknown;

    public UnityPanelViewModel(AppServices services)
    {
        this.services = services;
        services.Unity.StateChanged += (_, next) => MainViewModel.Post(() => Apply(next));
        services.SettingsChanged += (_, _) => MainViewModel.Post(ShowProject);
        Apply(services.Unity.State);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tone))]
    private bool connected;

    [ObservableProperty]
    private string summary = "";

    [ObservableProperty]
    private string? problem;

    /// <summary>The project the package is installed into: the one chosen, else the one that is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProject))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private string? projectPath;

    /// <summary>What is wrong with the project or its copy of the package, if anything.</summary>
    [ObservableProperty]
    private string? projectNote;

    [ObservableProperty]
    private string? installMessage;

    [ObservableProperty]
    private Tone installTone;

    public Tone Tone => Connected ? Tone.Good : Tone.Warning;

    public bool HasProject => ProjectPath is not null;

    /// <summary>What a send makes in the project, and the editors the package has been run in.</summary>
    public string About { get; } =
        $"A hero arrives under {UnityLink.DefaultDestination}/<hero> as one prefab with its skeleton, meshes, avatar and every clip, plus materials and textures for the " +
        $"render pipeline the project uses. Sending a hero again updates it. Tested with Unity {UnityPackageInstaller.TestedEditors}; other versions are not checked.";

    private void Apply(EditorState next)
    {
        state = next;
        Connected = next.Connected;
        Summary = next.Connected ? $"Connected: {next.Summary}" : next.Summary;
        Problem = next.Problem;
        ShowProject();
    }

    private void ShowProject()
    {
        ProjectPath = services.Settings.UnityProject ?? state.ProjectFile;
        var shipped = UnityPackageInstaller.ShippedVersion();
        if (ProjectPath is null)
        {
            ProjectNote = null;
        }
        else if (UnityPackageInstaller.CheckProject(ProjectPath) is { } wrong)
        {
            ProjectNote = wrong;
        }
        else if (UnityPackageInstaller.InstalledVersion(ProjectPath) is not { } installed)
        {
            ProjectNote = "The package is not in this project yet.";
        }
        else if (shipped is not null && installed < shipped)
        {
            ProjectNote = $"This project has package {installed.ToString(3)}; this app comes with {shipped.ToString(3)}. Install it again.";
        }
        else if (state.Connected && shipped is not null && (!Version.TryParse(state.PluginVersion, out var running) || running < shipped))
        {
            ProjectNote = $"The open editor still runs package {state.PluginVersion}. Click into it, and it loads {shipped.ToString(3)}.";
        }
        else
        {
            ProjectNote = null;
        }
    }

    private bool CanInstall() => ProjectPath is not null;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (UnityPackageInstaller.FindPackageSource() is not { } source)
        {
            InstallTone = Tone.Error;
            InstallMessage = $"The package's files (unity/{UnityPackageInstaller.PackageName}) are missing next to the app. Reinstall the app.";
            return;
        }

        var project = ProjectPath!;
        var result = await Task.Run(() => UnityPackageInstaller.Install(project, source));
        services.Logger.LogInformation("Unity package: {Message}", result.Message);
        InstallTone = result.Installed ? Tone.Good : Tone.Error;
        InstallMessage = result.Message;
        ShowProject();
        await services.Unity.RefreshAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task ChooseProject()
    {
        if (await DialogService.PickFolderAsync("Choose the Unity project's folder", ProjectPath) is { } project)
        {
            InstallMessage = services.UpdateSettings(s => s with { UnityProject = project });
            InstallTone = InstallMessage is null ? Tone.Neutral : Tone.Error;
            ShowProject();
        }
    }

    [RelayCommand]
    private async Task CheckAsync() => Apply(await services.Unity.RefreshAsync(CancellationToken.None));
}
