using System.Runtime.InteropServices;

namespace DeadlockTools.Viewport;

/// <summary>The few Win32 calls the native child viewport needs.</summary>
internal static partial class Win32
{
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsChild = 0x40000000;
    private const long WsVisible = 0x10000000;
    private const long WsClipSiblings = 0x04000000;
    private const long WsExNoActivate = 0x08000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetParent(nint child, nint parent);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint hwnd, out Rect rect);

    /// <summary>Turns a top-level GLFW window into a borderless child of <paramref name="parent"/> that never activates.</summary>
    public static void MakeChild(nint hwnd, nint parent)
    {
        SetWindowLongPtr(hwnd, GwlStyle, (nint)(WsChild | WsVisible | WsClipSiblings));
        SetWindowLongPtr(hwnd, GwlExStyle, (nint)WsExNoActivate);
        if (SetParent(hwnd, parent) == 0)
        {
            throw new InvalidOperationException($"SetParent failed with Win32 error {Marshal.GetLastPInvokeError()}.");
        }
    }

    public static (int Width, int Height) ClientSize(nint hwnd) =>
        GetClientRect(hwnd, out var rect) ? (rect.Right - rect.Left, rect.Bottom - rect.Top) : (0, 0);
}
