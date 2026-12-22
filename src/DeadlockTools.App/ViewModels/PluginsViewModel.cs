using CommunityToolkit.Mvvm.ComponentModel;
using DeadlockTools.App.Services;

namespace DeadlockTools.App.ViewModels;

/// <summary>The programs exports go to, each with its own add-on or plugin: Blender and Unreal Engine.</summary>
public sealed class PluginsViewModel(AppServices services) : ObservableObject
{
    public BlenderPanelViewModel Blender { get; } = new(services);

    public UnrealPanelViewModel Unreal { get; } = new(services);
}
