using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Index;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.IO;

namespace DeadlockTools.Source2.Vpk;

/// <summary>
/// VPK access: one open pak01 index and a VRF file loader over it. Read-only; nothing is ever written to the
/// game folder. Dispose to release the archive handles.
/// </summary>
public sealed class GameSession : IDisposable
{
    private readonly Package package;
    private readonly Lazy<ILookup<string, PackageEntry>> entriesByFolder;

    private GameSession(GameInstall install, Package package, GameFileLoader loader)
    {
        Install = install;
        this.package = package;
        Loader = loader;
        entriesByFolder = new Lazy<ILookup<string, PackageEntry>>(() => package.Entries!
            .SelectMany(static kv => kv.Value)
            .ToLookup(static e => e.DirectoryName ?? "", StringComparer.OrdinalIgnoreCase));
    }

    public GameInstall Install { get; }

    internal GameFileLoader Loader { get; }

    public static GameSession Open(GameInstall install, ILogger? logger = null)
    {
        if (!File.Exists(install.PakDirPath))
        {
            throw new AssetFailureException(FailureKind.GameNotFound, install.PakDirPath, $"{install.PakDirPath} does not exist.");
        }

        var package = new Package();
        try
        {
            package.Read(install.PakDirPath);
            var loader = new GameFileLoader(package, install.PakDirPath, logger ?? NullLogger.Instance);
            return new GameSession(install, package, loader);
        }
        catch (Exception e) when (e is not AssetFailureException)
        {
            package.Dispose();
            throw Resources.Classify(e, install.PakDirPath, "Could not open the game archive");
        }
    }

    /// <summary>Whether a compiled file exists, e.g. <c>models/heroes_staging/haze/haze.vmdl</c>.</summary>
    internal bool ExistsCompiled(string path) =>
        package.FindEntry(path + GameFileLoader.CompiledFileSuffix) is not null
        || Loader.FindFile(path + GameFileLoader.CompiledFileSuffix, logNotFound: false).PathOnDisk is not null;

    /// <summary>Loads a compiled resource or throws an <see cref="AssetFailureException"/> that says why not.</summary>
    internal Resource LoadCompiled(string path)
    {
        Resource? resource;
        try
        {
            resource = Loader.LoadFileCompiled(path);
        }
        catch (Exception e)
        {
            throw Resources.Classify(e, path, "Could not parse");
        }

        return resource ?? throw new AssetFailureException(FailureKind.MissingDependency, path, $"{path} is not in the game files.");
    }

    /// <summary>Compiled files in one folder of pak01 with one extension, as paths without the <c>_c</c> suffix.</summary>
    internal IEnumerable<string> ListFolder(string folder, string extension) =>
        entriesByFolder.Value[folder.TrimEnd('/')]
            .Where(e => string.Equals(e.TypeName, extension + GameFileLoader.CompiledFileSuffix, StringComparison.OrdinalIgnoreCase))
            .Select(static e => e.GetFullPath()[..^GameFileLoader.CompiledFileSuffix.Length]);

    /// <summary>Every compiled file of one type in pak01, as paths without the <c>_c</c> suffix.</summary>
    internal IEnumerable<string> ListAll(string extension) =>
        package.Entries!.TryGetValue(extension + GameFileLoader.CompiledFileSuffix, out var entries)
            ? entries.Select(static e => e.GetFullPath()[..^GameFileLoader.CompiledFileSuffix.Length])
            : [];

    internal Stream? OpenRaw(string path) => Loader.GetFileStream(path);

    /// <summary>The CRC32 the pak01 directory stores for a compiled file, or null when the file is not in it.</summary>
    public uint? CompiledChecksum(string path) => package.FindEntry(path + GameFileLoader.CompiledFileSuffix)?.CRC32;

    /// <summary>Every entry of the pak01 directory, with the CRC32 and size the directory stores. Reads no file data.</summary>
    public IReadOnlyList<IndexEntry> ListEntries() =>
        [.. package.Entries!.SelectMany(static kv => kv.Value)
            .Select(static e => new IndexEntry(e.GetFullPath(), e.TypeName, e.CRC32, e.TotalLength, e.ArchiveIndex))];

    /// <summary>The pak01 files on disk, so a refresh can say which archives a patch rewrote.</summary>
    public IReadOnlyList<ArchiveFile> ListArchives()
    {
        var folder = Path.GetDirectoryName(Install.PakDirPath)!;
        return [.. Directory.EnumerateFiles(folder, "pak01_*.vpk")
            .Select(static path => new FileInfo(path))
            .Select(static f => new ArchiveFile(f.Name, f.Length, f.LastWriteTimeUtc))
            .OrderBy(static a => a.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public void Dispose()
    {
        Loader.Dispose();
        package.Dispose();
    }
}
