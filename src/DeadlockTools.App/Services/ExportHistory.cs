using DeadlockTools.Core.Export;
using DeadlockTools.Core;

namespace DeadlockTools.App.Services;

/// <summary>A package found in the export folder.</summary>
public sealed record ExportedPackage(string Folder, string ManifestPath, string HeroName, string HeroId, int GameBuild, int ClipCount, DateTime Written, long Bytes, AssetKind Kind)
{
    /// <summary>A crate has no clips to count.</summary>
    public string ContentText => Kind == AssetKind.Map ? "map" : ClipCount == 0 ? "model" : Plural.Of(ClipCount, "clip");
}

/// <summary>Reads the packages in the export folder: every folder holding a manifest.json the app can read.</summary>
public static class ExportHistory
{
    public static IReadOnlyList<ExportedPackage> Scan(string exportFolder, out IReadOnlyList<string> problems)
    {
        var found = new List<ExportedPackage>();
        var notes = new List<string>();
        problems = notes;
        if (!Directory.Exists(exportFolder))
        {
            return found;
        }

        foreach (var folder in Directory.EnumerateDirectories(exportFolder))
        {
            var manifestPath = Path.Combine(folder, PackageManifest.FileName);
            // Folders starting with a dot are exports still being written (or abandoned by a crash).
            if (Path.GetFileName(folder).StartsWith('.') || !File.Exists(manifestPath))
            {
                continue;
            }

            try
            {
                var manifest = PackageManifest.FromJson(File.ReadAllText(manifestPath));
                var files = new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
                found.Add(new ExportedPackage(folder, manifestPath, manifest.Hero.Name, manifest.Hero.Id, manifest.GameBuild, manifest.Clips.Count,
                    File.GetLastWriteTime(manifestPath), files.Sum(static f => f.Length), manifest.Kind));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
            {
                notes.Add($"{manifestPath}: {e.Message}");
            }
        }

        return [.. found.OrderByDescending(static p => p.Written)];
    }
}
