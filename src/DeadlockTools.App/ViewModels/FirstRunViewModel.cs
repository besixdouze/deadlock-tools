using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeadlockTools.App.Services;
using DeadlockTools.Core.Game;

namespace DeadlockTools.App.ViewModels;

/// <summary>Detect the game, confirm the folder, offer the add-on, then land on Characters.</summary>
public sealed partial class FirstRunViewModel : ObservableObject
{
    private readonly AppServices services;
    private readonly MainViewModel main;

    public FirstRunViewModel(AppServices services, MainViewModel main)
    {
        this.services = services;
        this.main = main;
        Blender = new BlenderPanelViewModel(services);
    }

    public BlenderPanelViewModel Blender { get; }

    /// <summary>1: the game folder, 2: the Blender add-on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OnGameStep), nameof(OnBlenderStep))]
    private int step = 1;

    public bool OnGameStep => Step == 1;

    public bool OnBlenderStep => Step == 2;

    [ObservableProperty]
    private bool detecting = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Found))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private GameInstall? install;

    [ObservableProperty]
    private string? problem;

    public bool Found => Install is not null;

    public async Task DetectAsync()
    {
        Detecting = true;
        Install = await GameService.DetectAsync(CancellationToken.None);
        Detecting = false;
        Problem = Install is null
            ? "Steam does not list Deadlock in any of its libraries. Choose the folder Deadlock is installed in."
            : null;
    }

    [RelayCommand]
    private async Task ChooseFolder()
    {
        var folder = await DialogService.PickFolderAsync("Choose the Deadlock folder", Install?.InstallFolder);
        if (folder is null)
        {
            return;
        }

        var check = GameService.Validate(folder);
        if (check.IsSuccess)
        {
            Install = check.Value;
            Problem = null;
            services.UpdateSettings(s => s with { GameFolder = check.Value!.InstallFolder });
        }
        else
        {
            Problem = check.Error;
        }
    }

    [RelayCommand(CanExecute = nameof(Found))]
    private void Confirm() => Step = 2;

    [RelayCommand]
    private Task Finish()
    {
        services.UpdateSettings(s => s with { FirstRunDone = true });
        return main.FinishFirstRunAsync();
    }
}
