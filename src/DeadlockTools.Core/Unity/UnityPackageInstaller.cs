using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeadlockTools.Core.Unity;

public sealed record UnityInstallResult(bool Installed, string Message);

/// <summary>
/// Copies the package into a Unity project's Packages folder. Unity loads a package it finds there by itself, so the
/// project's own files, its package list included, are left alone. Used by <c>unity install</c> and the Plugins page.
/// </summary>
public static partial class UnityPackageInstaller
{
    public const string PackageName = "tools.deadlock.unity";
    public const string DescriptorName = "package.json";

    /// <summary>The oldest editor the package is written for (its package.json says the same).</summary>
    public static readonly Version OldestEditor = new(6000, 0);

    /// <summary>The editors the package has been run in. Others may work; nobody has checked.</summary>
    public const string TestedEditors = "6000.3 and 6000.7";

    /// <summary>unity/tools.deadlock.unity next to the executable, else in the parents of the current folder.</summary>
    public static string? FindPackageSource()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "unity", PackageName);
        if (File.Exists(Path.Combine(beside, DescriptorName)))
        {
            return beside;
        }

        for (var folder = new DirectoryInfo(Environment.CurrentDirectory); folder is not null; folder = folder.Parent)
        {
            var candidate = Path.Combine(folder.FullName, "unity", PackageName);
            if (File.Exists(Path.Combine(candidate, DescriptorName)))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>The version of the package that comes with this app, or null when its files are missing.</summary>
    public static Version? ShippedVersion() => FindPackageSource() is { } source ? ReadVersion(source) : null;

    /// <summary>The folder the package has, or would get, in a project.</summary>
    public static string InstallFolder(string project) => Path.Combine(Path.GetFullPath(project), "Packages", PackageName);

    /// <summary>The version installed in a project, or null when the package is not there.</summary>
    public static Version? InstalledVersion(string project) => ReadVersion(InstallFolder(project));

    /// <summary>Null when the folder is a Unity project this can install into, else why not.</summary>
    public static string? CheckProject(string? project)
    {
        if (string.IsNullOrWhiteSpace(project))
        {
            return "No Unity project chosen.";
        }

        if (!Directory.Exists(project))
        {
            return $"No folder at {project}.";
        }

        var versionFile = Path.Combine(project, "ProjectSettings", "ProjectVersion.txt");
        if (!Directory.Exists(Path.Combine(project, "Assets")) || !File.Exists(versionFile))
        {
            return $"{project} is not a Unity project. Choose the folder that holds Assets and ProjectSettings.";
        }

        // "m_EditorVersion: 6000.7.1f1"
        var match = EditorVersion().Match(File.ReadAllText(versionFile));
        return match.Success && Version.TryParse(match.Groups[2].Value, out var version) && version < OldestEditor
            ? $"This project is for Unity {match.Groups[1].Value}. The package needs Unity {OldestEditor} (Unity 6) or newer."
            : null;
    }

    /// <summary>
    /// Replaces the package's folder in the project with the copy from <paramref name="source"/>. Only files under
    /// Packages\tools.deadlock.unity are written or removed.
    /// </summary>
    public static UnityInstallResult Install(string project, string source)
    {
        if (CheckProject(project) is { } problem)
        {
            return new UnityInstallResult(false, problem);
        }

        if (ReadVersion(source) is not { } version)
        {
            return new UnityInstallResult(false, $"The package's files in {source} are not complete: {DescriptorName} is missing or has no version.");
        }

        var target = InstallFolder(project);
        try
        {
            // Unity projects are often in a synced Documents folder, where folders are read-only.
            FolderTree.Delete(target);
            Copy(new DirectoryInfo(source), target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new UnityInstallResult(false, $"The package could not be copied to {target}: {e.Message}");
        }

        return new UnityInstallResult(true,
            $"Installed {Branding.ProductName} {version.ToString(3)} in {target}. Open the project, or click into the editor if it is open: Unity loads the package by itself.");
    }

    private static void Copy(DirectoryInfo from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in from.EnumerateFiles())
        {
            file.CopyTo(Path.Combine(to, file.Name), overwrite: true);
        }

        foreach (var folder in from.EnumerateDirectories())
        {
            Copy(folder, Path.Combine(to, folder.Name));
        }
    }

    private static Version? ReadVersion(string packageFolder)
    {
        var descriptor = Path.Combine(packageFolder, DescriptorName);
        if (!File.Exists(descriptor))
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(descriptor));
            return json.RootElement.TryGetProperty("version", out var name) && Version.TryParse(name.GetString(), out var version) ? version : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"m_EditorVersion:\s*((\d+\.\d+)\S*)")]
    private static partial Regex EditorVersion();
}
