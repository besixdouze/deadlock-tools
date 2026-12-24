using CommunityToolkit.Mvvm.ComponentModel;
using DeadlockTools.App.Services;

namespace DeadlockTools.App.ViewModels;

/// <summary>The programs exports go to, each with its own add-on, plugin or package: Blender, Unreal Engine and Unity.</summary>
public sealed class PluginsViewModel(AppServices services) : ObservableObject
{
    public BlenderPanelViewModel Blender { get; } = new(services);

    public UnrealPanelViewModel Unreal { get; } = new(services);

    public UnityPanelViewModel Unity { get; } = new(services);
}
