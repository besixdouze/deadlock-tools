namespace DeadlockTools.Core.Index;

/// <summary>Pure comparison of two index states. Paths compare case-insensitively, as the VPK does.</summary>
public static class IndexDiffer
{
    public static List<EntryChange> Diff(IReadOnlyDictionary<string, IndexEntry> before, IReadOnlyCollection<IndexEntry> after)
    {
        var changes = new List<EntryChange>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in after)
        {
            if (!seen.Add(entry.Path))
            {
                continue;
            }

            if (!before.TryGetValue(entry.Path, out var old))
            {
                changes.Add(new EntryChange(entry.Path, entry.Kind, ChangeKind.Added, null, entry.Crc32));
            }
            else if (old.Crc32 != entry.Crc32 || old.Size != entry.Size)
            {
                changes.Add(new EntryChange(entry.Path, entry.Kind, ChangeKind.Modified, old.Crc32, entry.Crc32));
            }
        }

        foreach (var (path, old) in before)
        {
            if (!seen.Contains(path))
            {
                changes.Add(new EntryChange(path, old.Kind, ChangeKind.Removed, old.Crc32, null));
            }
        }

        return changes;
    }

    /// <summary>Archives whose size or write time differ, plus added and removed ones.</summary>
    public static List<string> ChangedArchives(IReadOnlyCollection<ArchiveFile> before, IReadOnlyCollection<ArchiveFile> after)
    {
        var old = before.ToDictionary(static a => a.Name, StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        foreach (var archive in after)
        {
            if (!old.Remove(archive.Name, out var previous))
            {
                result.Add($"{archive.Name} (new)");
            }
            else if (previous.Size != archive.Size || previous.LastWriteUtc != archive.LastWriteUtc)
            {
                result.Add(archive.Name);
            }
        }

        result.AddRange(old.Keys.Select(static name => $"{name} (removed)"));
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    /// <summary>The changes that touch a hero's dependencies, by path.</summary>
    public static List<EntryChange> Affecting(IEnumerable<string> dependencies, IReadOnlyDictionary<string, EntryChange> changesByPath) =>
        [.. dependencies.Select(d => changesByPath.GetValueOrDefault(d)).OfType<EntryChange>()];

    /// <summary>"model modified; 3 clips modified, 1 clip removed", from the changes that touch one hero.</summary>
    public static string Summarize(IReadOnlyCollection<EntryChange> changes)
    {
        var parts = changes
            .GroupBy(static c => (c.Kind, c.Change))
            .OrderBy(static g => g.Key.Kind).ThenBy(static g => g.Key.Change switch { ChangeKind.Modified => 0, ChangeKind.Added => 1, _ => 2 })
            .Select(static g => $"{g.Count()} {Noun(g.Key.Kind, g.Count())} {g.Key.Change.ToString().ToLowerInvariant()}");
        return string.Join(", ", parts);
    }

    private static string Noun(ResourceKind kind, int count)
    {
        var noun = kind switch
        {
            ResourceKind.AnimGraph => "animation graph",
            _ => kind.ToString().ToLowerInvariant(),
        };
        return count == 1 ? noun : noun + "s";
    }
}
