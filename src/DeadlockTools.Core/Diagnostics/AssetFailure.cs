namespace DeadlockTools.Core.Diagnostics;

/// <summary>Why something failed, so a report can say what kind of fix it needs.</summary>
public enum FailureKind
{
    /// <summary>The file exists but the parser does not understand its version or layout. Usually needs a newer VRF.</summary>
    UnsupportedFormat,

    /// <summary>The file could not be read at all: truncated, bad header, checksum mismatch.</summary>
    CorruptedResource,

    /// <summary>A file another file refers to is not in the game.</summary>
    MissingDependency,

    /// <summary>Files load, but a link between them is wrong: a hero with no model, a clip on a skeleton that does not fit.</summary>
    BrokenRelationship,

    /// <summary>Parsing worked, the glTF or texture conversion did not.</summary>
    ExportConversion,

    /// <summary>The package was written, Blender could not import it.</summary>
    BlenderImport,

    /// <summary>The package was written, Unreal Engine could not import it.</summary>
    UnrealImport,

    /// <summary>The package was written, Unity could not import it.</summary>
    UnityImport,

    /// <summary>The game folder itself is missing or not a Deadlock install.</summary>
    GameNotFound,
}

/// <summary>A failure tied to one asset. Catch it at the asset level so one broken asset never breaks a list.</summary>
public sealed class AssetFailureException : Exception
{
    public AssetFailureException(FailureKind kind, string assetPath, string message, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
        AssetPath = assetPath;
    }

    public FailureKind Kind { get; }

    /// <summary>Game path of the asset, e.g. <c>models/heroes_staging/haze/haze.vmdl</c>.</summary>
    public string AssetPath { get; }
}

public static class FailureKinds
{
    public static string Describe(FailureKind kind) => kind switch
    {
        FailureKind.UnsupportedFormat => "Unsupported resource format",
        FailureKind.CorruptedResource => "Corrupted resource",
        FailureKind.MissingDependency => "Missing dependency",
        FailureKind.BrokenRelationship => "Broken resource relationship",
        FailureKind.ExportConversion => "Export conversion failure",
        FailureKind.BlenderImport => "Blender import failure",
        FailureKind.UnrealImport => "Unreal Engine import failure",
        FailureKind.UnityImport => "Unity import failure",
        FailureKind.GameNotFound => "Game not found",
        _ => kind.ToString(),
    };

    /// <summary>What the maintainer usually does about it.</summary>
    public static string Remedy(FailureKind kind) => kind switch
    {
        FailureKind.UnsupportedFormat => "Check for a newer ValveResourceFormat release; the game may have changed the file version.",
        FailureKind.CorruptedResource => "Verify the game files in Steam. If it persists, report the path.",
        FailureKind.MissingDependency => "The game moved or removed a file. Check the patch report for moved models.",
        FailureKind.BrokenRelationship => "Usually an overrides.json edit, or a code fix in DeadlockTools.Source2.",
        FailureKind.ExportConversion => "A code fix in DeadlockTools.Source2, or a VRF exporter issue.",
        FailureKind.BlenderImport => "Check the add-on log in Blender's console and the package report.md.",
        FailureKind.UnrealImport => "Check the editor's Output Log (LogInterchange, LogPython) and the package report.md.",
        FailureKind.UnityImport => "Check Unity's Console window and the package report.md.",
        FailureKind.GameNotFound => "Pick the Deadlock folder by hand.",
        _ => "",
    };
}
