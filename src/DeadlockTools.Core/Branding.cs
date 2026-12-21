using System.Reflection;

namespace DeadlockTools.Core;

/// <summary>
/// Product naming in one place. Values come from Directory.Build.props through assembly metadata,
/// so a rename is an edit to that file only.
/// </summary>
public static class Branding
{
    private static readonly Dictionary<string, string> Metadata = typeof(Branding).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Where(static a => a.Key.StartsWith("Dt", StringComparison.Ordinal) && a.Value is not null)
        .ToDictionary(static a => a.Key, static a => a.Value!);

    public static string ProductName => Metadata["DtProductName"];
    public static string ProductSite => Metadata["DtProductSite"];
    public static string ExeName => Metadata["DtExeName"];
    public static string DataFolderName => Metadata["DtDataFolderName"];
    public static string AddonId => Metadata["DtAddonId"];

    /// <summary>https URL of the newest overrides.json, or empty when only the bundled copy is used.</summary>
    public static string OverridesUrl => Metadata.GetValueOrDefault("DtOverridesUrl") ?? "";

    /// <summary>The installer's package id; it names the install folder, never the data folder.</summary>
    public static string PackId => Metadata["DtPackId"];

    /// <summary>The public source repository (https).</summary>
    public static string RepositoryUrl => Metadata["DtRepositoryUrl"];

    /// <summary>Shown wherever the product name appears.</summary>
    public static string Disclaimer => Metadata["DtDisclaimer"];

    public static string AppVersion =>
        typeof(Branding).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    /// <summary>Per-user data folder, e.g. %LOCALAPPDATA%\DeadlockTools.</summary>
    public static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName);
}
