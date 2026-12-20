using DeadlockTools.Core.Diagnostics;

namespace DeadlockTools.Source2.Vpk;

internal static class Resources
{
    /// <summary>
    /// Maps a parser exception to a failure kind. VRF signals an unknown version with NotSupported or
    /// NotImplemented exceptions or a message about the version; a read past the end or a bad magic means
    /// the bytes are damaged.
    /// </summary>
    public static AssetFailureException Classify(Exception e, string path, string what)
    {
        if (e is AssetFailureException failure)
        {
            return failure;
        }

        var kind = e switch
        {
            NotSupportedException or NotImplementedException => FailureKind.UnsupportedFormat,
            InvalidDataException when e.Message.Contains("version", StringComparison.OrdinalIgnoreCase) => FailureKind.UnsupportedFormat,
            FileNotFoundException or DirectoryNotFoundException => FailureKind.MissingDependency,
            EndOfStreamException or InvalidDataException or IOException => FailureKind.CorruptedResource,
            _ when e.GetType().Name.Contains("UnexpectedMagic", StringComparison.Ordinal) => FailureKind.CorruptedResource,
            _ => FailureKind.UnsupportedFormat,
        };

        return new AssetFailureException(kind, path, $"{what} {path}: {e.Message}", e);
    }
}
