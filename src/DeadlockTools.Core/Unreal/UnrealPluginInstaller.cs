using System.Text.Json;

namespace DeadlockTools.Core.Unreal;

public sealed record UnrealInstallResult(bool Installed, string Message);

/// <summary>
/// Copies the plugin into an Unreal project's Plugins folder. The plugin is Python and data only, so nothing is
/// compiled, and the project file is left alone: Unreal turns on a plugin it finds in a project's Plugins folder, and
/// the plugins it needs with it. Used by <c>unreal install</c> and the app's Plugins page.
/// </summary>
public static class UnrealPluginInstaller
{
    public const string PluginName = "DeadlockTools";
    public const string DescriptorName = PluginName + ".uplugin";

    /// <summary>The only engine version the plugin has been run in. Others may work; nobody has checked.</summary>
    public static readonly Version TestedEngine = new(5, 8);

    /// <summary>unreal/DeadlockTools next to the executable, else in the parents of the current folder.</summary>
    public static string? FindPluginSource()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "unreal", PluginName);
        if (File.Exists(Path.Combine(beside, DescriptorName)))
        {
            return beside;
        }

        for (var folder = new DirectoryInfo(Environment.CurrentDirectory); folder is not null; folder = folder.Parent)
        {
            var candidate = Path.Combine(folder.FullName, "unreal", PluginName);
            if (File.Exists(Path.Combine(candidate, DescriptorName)))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>The version of the plugin that comes with this app, or null when its files are missing.</summary>
    public static Version? ShippedVersion() => FindPluginSource() is { } source ? ReadVersion(Path.Combine(source, DescriptorName)) : null;

    /// <summary>The folder the plugin has, or would get, in a project.</summary>
    public static string InstallFolder(string projectFile) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectFile))!, "Plugins", PluginName);

    /// <summary>The version installed in a project, or null when the plugin is not there.</summary>
    public static Version? InstalledVersion(string projectFile) => ReadVersion(Path.Combine(InstallFolder(projectFile), DescriptorName));

    /// <summary>Null when the file is an Unreal project this can install into, else why not.</summary>
    public static string? CheckProject(string? projectFile)
    {
        if (string.IsNullOrWhiteSpace(projectFile))
        {
            return "No Unreal project chosen.";
        }

        if (!string.Equals(Path.GetExtension(projectFile), ".uproject", StringComparison.OrdinalIgnoreCase))
        {
            return $"{projectFile} is not a .uproject file.";
        }

        return File.Exists(projectFile) ? null : $"No project at {projectFile}.";
    }

    /// <summary>
    /// Replaces the plugin's folder in the project with the copy from <paramref name="source"/>. Only files under
    /// Plugins\DeadlockTools are written or removed.
    /// </summary>
    public static UnrealInstallResult Install(string projectFile, string source)
    {
        if (CheckProject(projectFile) is { } problem)
        {
            return new UnrealInstallResult(false, problem);
        }

        if (ReadVersion(Path.Combine(source, DescriptorName)) is not { } version)
        {
            return new UnrealInstallResult(false, $"The plugin's files in {source} are not complete: {DescriptorName} is missing or has no version.");
        }

        var target = InstallFolder(projectFile);
        try
        {
            // Unreal projects are often in a synced Documents folder, where folders are read-only.
            FolderTree.Delete(target);
            Copy(new DirectoryInfo(source), target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new UnrealInstallResult(false, $"The plugin could not be copied to {target}: {e.Message}");
        }

        return new UnrealInstallResult(true,
            $"Installed {Branding.ProductName} {version.ToString(3)} in {target}. Open the project, or restart the editor if it is open: the plugin starts with it.");
    }

    private static void Copy(DirectoryInfo from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in from.EnumerateFiles())
        {
            file.CopyTo(Path.Combine(to, file.Name), overwrite: true);
        }

        // Python's caches are not part of the plugin.
        foreach (var folder in from.EnumerateDirectories().Where(static d => d.Name != "__pycache__"))
        {
            Copy(folder, Path.Combine(to, folder.Name));
        }
    }

    private static Version? ReadVersion(string descriptor)
    {
        if (!File.Exists(descriptor))
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(descriptor));
            return json.RootElement.TryGetProperty("VersionName", out var name) && Version.TryParse(name.GetString(), out var version) ? version : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
