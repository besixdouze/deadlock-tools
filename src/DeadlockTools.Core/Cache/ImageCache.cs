using System.Text.RegularExpressions;

namespace DeadlockTools.Core.Cache;

/// <summary>
/// Decoded images on disk, keyed by what they were decoded from (an id and the game file's checksum), so a patch
/// that changes an image makes a new key and an unchanged one is never decoded twice. Past
/// <see cref="MaxBytes"/> the least recently used files go first.
/// </summary>
public sealed partial class ImageCache(string folder, long maxBytes)
{
    public const long DefaultMaxBytes = 256L * 1024 * 1024;

    public static string DefaultFolder => Path.Combine(Branding.DataFolder, "cache", "images");

    public string Folder => folder;

    public long MaxBytes { get; set; } = maxBytes;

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
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, data);
        File.Move(temporary, path, overwrite: true);
        Trim();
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
    }

    /// <summary>Deletes the least recently used files until the cache fits <see cref="MaxBytes"/>.</summary>
    public void Trim()
    {
        var files = Files().OrderBy(static f => f.LastWriteTimeUtc).ToList();
        var total = files.Sum(static f => f.Length);
        foreach (var file in files)
        {
            if (total <= MaxBytes)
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
    }

    private string PathOf(string key) => Path.Combine(folder, Safe().Replace(key, "_") + ".png");

    private IEnumerable<FileInfo> Files() =>
        Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*.png") : [];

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
