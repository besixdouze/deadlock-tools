using CommunityToolkit.Mvvm.ComponentModel;
using DeadlockTools.App.Services;

namespace DeadlockTools.App.ViewModels;

/// <summary>
/// The programs exports go to. Blender works; Unreal Engine is on the page because the owner plans it, and says so:
/// its button stays off until there is a plugin behind it.
/// </summary>
public sealed class PluginsViewModel(AppServices services) : ObservableObject
{
    public BlenderPanelViewModel Blender { get; } = new(services);
}
