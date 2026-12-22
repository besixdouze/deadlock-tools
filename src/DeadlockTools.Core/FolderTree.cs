namespace DeadlockTools.Core;

/// <summary>Removing a folder the app wrote, wherever the user keeps it.</summary>
public static class FolderTree
{
    /// <summary>The waits between attempts when another program holds something open for a moment: 1.5 s in all.</summary>
    private static readonly int[] RetryDelaysMs = [100, 200, 400, 800];

    /// <summary>
    /// Deletes a folder and everything in it. Unlike <see cref="Directory.Delete(string, bool)"/> it also removes
    /// read-only folders and files: OneDrive marks every folder it syncs read-only, Documents is often synced, and
    /// Windows refuses to remove a read-only folder ("Access to the path is denied").
    /// </summary>
    /// <exception cref="IOException">Something in it is still in use after a few attempts.</exception>
    public static void Delete(string folder)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var root = new DirectoryInfo(folder);
                if (!root.Exists)
                {
                    return;
                }

                ClearReadOnly(root);
                root.Delete(recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == RetryDelaysMs.Length)
                {
                    throw e as IOException ?? new IOException(e.Message, e);
                }

                Thread.Sleep(RetryDelaysMs[attempt]);
            }
        }
    }

    /// <returns>False when the folder is still there; nothing is thrown.</returns>
    public static bool TryDelete(string folder)
    {
        try
        {
            Delete(folder);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static void ClearReadOnly(FileSystemInfo entry)
    {
        if ((entry.Attributes & FileAttributes.ReadOnly) != 0)
        {
            entry.Attributes &= ~FileAttributes.ReadOnly;
        }

        // A link to somewhere else is removed as a link; what it points at is not ours to change.
        if (entry is DirectoryInfo { LinkTarget: null } folder)
        {
            foreach (var child in folder.EnumerateFileSystemInfos())
            {
                ClearReadOnly(child);
            }
        }
    }
}
