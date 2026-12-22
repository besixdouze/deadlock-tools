using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace DeadlockTools.App.Services;

/// <summary>Windows' own folder and file pickers, for view models.</summary>
public static class DialogService
{
    private static TopLevel? owner;

    public static void Attach(TopLevel topLevel) => owner = topLevel;

    /// <returns>The chosen folder's path, or null when cancelled.</returns>
    public static async Task<string?> PickFolderAsync(string title, string? start)
    {
        if (owner is null)
        {
            return null;
        }

        var startFolder = start is { Length: > 0 } && Directory.Exists(start) ? await owner.StorageProvider.TryGetFolderFromPathAsync(start) : null;
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = startFolder,
        });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    /// <returns>The chosen .exe's path, or null when cancelled.</returns>
    public static Task<string?> PickExeAsync(string title, string? start) => PickFileAsync(title, start, "Programs", "*.exe");

    /// <param name="start">A file whose folder the picker opens in, when it exists.</param>
    /// <returns>The chosen file's path, or null when cancelled.</returns>
    public static async Task<string?> PickFileAsync(string title, string? start, string typeName, string pattern)
    {
        if (owner is null)
        {
            return null;
        }

        var folder = start is { Length: > 0 } ? Path.GetDirectoryName(start) : null;
        var startFolder = folder is not null && Directory.Exists(folder) ? await owner.StorageProvider.TryGetFolderFromPathAsync(folder) : null;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = startFolder,
            FileTypeFilter = [new FilePickerFileType(typeName) { Patterns = [pattern] }],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }
}
