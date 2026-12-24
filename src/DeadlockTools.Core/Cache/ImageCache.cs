using System.Text.RegularExpressions;

namespace DeadlockTools.Core.Cache;

/// <summary>
/// Decoded images on disk, keyed by what they were decoded from (an id and the game file's checksum), so a patch
/// that changes an image makes a new key and an unchanged one is never decoded twice. Past
/// <see cref="MaxBytes"/> the least recently used files go first. A key names a PNG unless it ends in <c>.webp</c>.
/// </summary>
public sealed partial class ImageCache(string folder, long maxBytes)
{
    public const long DefaultMaxBytes = 256L * 1024 * 1024;

    private const string WebP = ".webp";

    /// <summary>How full the cache is after a trim, so that the next picture does not trim it again.</summary>
    private const double TrimmedTo = 0.9;

    private readonly Lock counting = new();

    /// <summary>The bytes in the folder: counted once, then kept, because listing thousands of files for every picture is slow.</summary>
    private long? counted;

    public static string DefaultFolder => Path.Combine(Branding.DataFolder, "cache", "images");

    public string Folder => folder;

    public long MaxBytes { get; set; } = maxBytes;

    /// <summary>What still fits before older pictures have to go.</summary>
    public long Room => MaxBytes - Counted();

    /// <summary>A file-name-safe key, e.g. <c>hero_haze-1a2b3c4d-256</c>.</summary>
    public static string Key(string id, uint checksum, int size) => $"{Safe().Replace(id.ToLowerInvariant(), "_")}-{checksum:x8}-{size}";

    public byte[]? TryRead(string key)
    {
        var path = PathOf(key);
        try
        {
            var bytes = File.ReadAllBytes(path);
            // Last access times are often not kept by Windows; the write time marks use instead.
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return bytes;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public void Write(string key, byte[] data)
    {
        Directory.CreateDirectory(folder);
        var path = PathOf(key);
        var existing = new FileInfo(path);
        var before = existing.Exists ? existing.Length : 0;
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, data);
        File.Move(temporary, path, overwrite: true);
        lock (counting)
        {
            counted += data.Length - before;
        }

        if (Room < 0)
        {
            Trim();
        }
    }

    public bool Contains(string key) => File.Exists(PathOf(key));

    /// <summary>The keys of the pictures whose key starts like this.</summary>
    public IReadOnlySet<string> Keys(string prefix) =>
        Files().Where(f => f.Name.StartsWith(prefix, StringComparison.Ordinal)).Select(static f => f.Extension == WebP ? f.Name : Path.GetFileNameWithoutExtension(f.Name)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Deletes a picture nothing asks for any more, such as one of a model that a patch changed.</summary>
    public void Remove(string key)
    {
        var file = new FileInfo(PathOf(key));
        var length = file.Exists ? file.Length : 0;
        if (length > 0 && TryDelete(file))
        {
            lock (counting)
            {
                counted -= length;
            }
        }
    }

    public long SizeBytes() => Files().Sum(static f => f.Length);

    public int Count() => Files().Count();

    /// <summary>Deletes every cached file; files another process holds open stay.</summary>
    public void Clear()
    {
        foreach (var file in Files())
        {
            TryDelete(file);
        }

        Count(SizeBytes());
    }

    /// <summary>When the cache is over <see cref="MaxBytes"/>, deletes the least recently used files until it fits with some room.</summary>
    public void Trim()
    {
        var files = Files().OrderBy(static f => f.LastWriteTimeUtc).ToList();
        var total = files.Sum(static f => f.Length);
        var goal = total > MaxBytes ? MaxBytes * TrimmedTo : MaxBytes;
        foreach (var file in files)
        {
            if (total <= goal)
            {
                break;
            }

            // FileInfo reads the file again after Delete, so take the length first.
            var length = file.Length;
            if (TryDelete(file))
            {
                total -= length;
            }
        }

        Count(total);
    }

    private long Counted()
    {
        lock (counting)
        {
            return counted ??= SizeBytes();
        }
    }

    private void Count(long bytes)
    {
        lock (counting)
        {
            counted = bytes;
        }
    }

    private string PathOf(string key)
    {
        var name = Safe().Replace(key, "_");
        return Path.Combine(folder, name.EndsWith(WebP, StringComparison.Ordinal) ? name : name + ".png");
    }

    private IEnumerable<FileInfo> Files() =>
        Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles().Where(static f => f.Extension is ".png" or WebP) : [];

    private static bool TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    [GeneratedRegex("[^a-z0-9_.-]", RegexOptions.IgnoreCase)]
    private static partial Regex Safe();
}
