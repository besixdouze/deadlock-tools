using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core.Unreal;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.ViewModels;

/// <summary>The Unreal plugin's connection, the project it goes into, and installing it. Used on the Plugins page.</summary>
public sealed partial class UnrealPanelViewModel : ObservableObject
{
    private readonly AppServices services;
    private UnrealState state = UnrealState.Unknown;

    public UnrealPanelViewModel(AppServices services)
    {
        this.services = services;
        services.Unreal.StateChanged += (_, next) => MainViewModel.Post(() => Apply(next));
        services.SettingsChanged += (_, _) => MainViewModel.Post(ShowProject);
        Apply(services.Unreal.State);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tone))]
    private bool connected;

    [ObservableProperty]
    private string summary = "";

    [ObservableProperty]
    private string? problem;

    /// <summary>The project the plugin is installed into: the one chosen, else the one that is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProject))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private string? projectPath;

    /// <summary>What is wrong with the project or its copy of the plugin, if anything.</summary>
    [ObservableProperty]
    private string? projectNote;

    [ObservableProperty]
    private string? installMessage;

    [ObservableProperty]
    private Tone installTone;

    public Tone Tone => Connected ? Tone.Good : Tone.Warning;

    public bool HasProject => ProjectPath is not null;

    /// <summary>What a send makes in the project, and the one engine version the plugin has been run in.</summary>
    public string About { get; } =
        $"A hero arrives in the Content Browser under {UnrealLink.DefaultDestination}/<hero> as one skeletal mesh, its skeleton, materials, textures " +
        $"and an animation sequence for each clip. Sending a hero again updates it. Tested with Unreal Engine {UnrealPluginInstaller.TestedEngine}; other versions are not checked.";

    private void Apply(UnrealState next)
    {
        state = next;
        Connected = next.Connected;
        Summary = next.Connected ? $"Connected: {next.Summary}" : next.Summary;
        Problem = next.Problem;
        ShowProject();
    }

    private void ShowProject()
    {
        ProjectPath = services.Settings.UnrealProject ?? state.Connection?.ProjectFile;
        var shipped = UnrealPluginInstaller.ShippedVersion();
        if (ProjectPath is null)
        {
            ProjectNote = null;
        }
        else if (UnrealPluginInstaller.CheckProject(ProjectPath) is { } wrong)
        {
            ProjectNote = wrong;
        }
        else if (UnrealPluginInstaller.InstalledVersion(ProjectPath) is not { } installed)
        {
            ProjectNote = "The plugin is not in this project yet.";
        }
        else if (shipped is not null && installed < shipped)
        {
            ProjectNote = $"This project has plugin {installed.ToString(3)}; this app comes with {shipped.ToString(3)}. Install it again, then restart the editor.";
        }
        else if (state.Connected && shipped is not null && (!Version.TryParse(state.PluginVersion, out var running) || running < shipped))
        {
            ProjectNote = $"The open editor still runs plugin {state.PluginVersion}. Restart it to load {shipped.ToString(3)}.";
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
        if (UnrealPluginInstaller.FindPluginSource() is not { } source)
        {
            InstallTone = Tone.Error;
            InstallMessage = $"The plugin's files (unreal/{UnrealPluginInstaller.PluginName}) are missing next to the app. Reinstall the app.";
            return;
        }

        var project = ProjectPath!;
        var result = await Task.Run(() => UnrealPluginInstaller.Install(project, source));
        services.Logger.LogInformation("Unreal plugin: {Message}", result.Message);
        InstallTone = result.Installed ? Tone.Good : Tone.Error;
        InstallMessage = result.Message;
        ShowProject();
        await services.Unreal.RefreshAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task ChooseProject()
    {
        if (await DialogService.PickFileAsync("Choose the Unreal project (.uproject)", ProjectPath, "Unreal Engine projects", "*.uproject") is { } project)
        {
            InstallMessage = services.UpdateSettings(s => s with { UnrealProject = project });
            InstallTone = InstallMessage is null ? Tone.Neutral : Tone.Error;
            ShowProject();
        }
    }

    [RelayCommand]
    private async Task CheckAsync() => Apply(await services.Unreal.RefreshAsync(CancellationToken.None));
}
