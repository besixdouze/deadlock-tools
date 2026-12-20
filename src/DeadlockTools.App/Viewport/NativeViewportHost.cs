using Avalonia.Controls;
using Avalonia.Platform;
using DeadlockTools.Viewport;

namespace DeadlockTools.App.Viewport;

/// <summary>
/// Shows a <see cref="HeroViewport"/> in its own GLFW window, reparented as a native child of this control. The
/// child always covers Avalonia content drawn in the same place.
/// </summary>
public sealed class NativeViewportHost(HeroViewport viewport) : NativeControlHost
{
    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var hwnd = viewport.CreateChildWindow(parent.Handle);
        viewport.Start();
        return new PlatformHandle(hwnd, "HWND");
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        // The viewport owns the GLFW window and destroys it when disposed.
    }
}
