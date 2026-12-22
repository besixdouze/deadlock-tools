namespace DeadlockTools.Core.Export;

/// <summary>
/// Puts a finished package where an earlier one is, without a moment in which the earlier one is half deleted.
/// Export folders often sit in a synced Documents folder (OneDrive), where folders are read-only and a sync client
/// or a file window can hold one open: deleting file by file then stops in the middle and loses the old export and
/// the new. That happened to a real export.
/// </summary>
public static class PackageFolders
{
    private const string OldMarker = ".old-";

    /// <summary>The waits between attempts at a step another program is holding up: 1.5 s in all.</summary>
    private static readonly int[] RetryDelaysMs = [100, 200, 400, 800];

    /// <summary>
    /// Moves <paramref name="workFolder"/> to <paramref name="finalFolder"/>. An earlier package there is first moved
    /// aside in one rename, which either happens or does not, and removed only once the new one is in place.
    /// </summary>
    /// <returns>A warning when the earlier package could not be removed completely, else null.</returns>
    /// <exception cref="IOException">
    /// The folder there is not a package, or another program is using it. In both cases it is as it was, and
    /// <paramref name="workFolder"/> is still there for the caller to remove.
    /// </exception>
    public static string? Replace(string workFolder, string finalFolder)
    {
        var parent = Path.GetDirectoryName(finalFolder) ?? throw new IOException($"{finalFolder} has no parent folder.");
        var name = Path.GetFileName(finalFolder);
        RemoveLeftovers(parent, name);

        string? aside = null;
        if (Directory.Exists(finalFolder))
        {
            // Only replace something that is one of our packages, or the empty folders an interrupted replace left.
            if (!File.Exists(Path.Combine(finalFolder, PackageManifest.FileName)) && Directory.EnumerateFiles(finalFolder, "*", SearchOption.AllDirectories).Any())
            {
                throw new IOException($"{finalFolder} exists and is not an export package; it was left alone.");
            }

            aside = Path.Combine(parent, $".{name}{OldMarker}{Guid.NewGuid().ToString("N")[..8]}");
            if (Attempt(() => Directory.Move(finalFolder, aside)) is { } held)
            {
                throw new IOException(
                    $"The earlier export in {finalFolder} is in use by another program (a sync client such as OneDrive, a file window, or the program " +
                    $"that imported it), so it was left as it was: {held.Message} Close that program or export again in a moment.", held);
            }
        }

        if (Attempt(() => Directory.Move(workFolder, finalFolder)) is { } failed)
        {
            if (aside is not null)
            {
                // Put the earlier package back; if even that fails it is whole under the other name.
                Attempt(() => Directory.Move(aside, finalFolder));
            }

            throw new IOException($"The new export could not be moved to {finalFolder}: {failed.Message}", failed);
        }

        return aside is not null && !FolderTree.TryDelete(aside)
            ? $"The earlier export could not be removed completely; what is left of it is in {aside}."
            : null;
    }

    /// <summary>Earlier packages a replace could not remove at the time. The next export tries again, quietly.</summary>
    private static void RemoveLeftovers(string parent, string name)
    {
        try
        {
            foreach (var old in Directory.EnumerateDirectories(parent, $".{name}{OldMarker}*"))
            {
                // Still held? It stays hidden from the Exports page: its name starts with a dot.
                FolderTree.TryDelete(old);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The export folder itself cannot be listed; the move that follows reports it.
        }
    }

    /// <returns>Null when the step went through, else the last failure.</returns>
    private static Exception? Attempt(Action step)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                step();
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == RetryDelaysMs.Length)
                {
                    return e;
                }

                Thread.Sleep(RetryDelaysMs[attempt]);
            }
        }
    }
}
