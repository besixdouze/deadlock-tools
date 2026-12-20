using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace DeadlockTools.App.Services;

/// <summary>The window's clipboard, for copy buttons in view models.</summary>
public static class ClipboardService
{
    private static TopLevel? owner;

    public static void Attach(TopLevel topLevel) => owner = topLevel;

    public static async Task SetTextAsync(string text)
    {
        if (owner?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }
}
