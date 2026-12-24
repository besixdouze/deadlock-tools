using System.Globalization;

namespace DeadlockTools.Core;

/// <summary>Counts as the interface writes them: "1 clip", "3 meshes", "1,204 textures".</summary>
public static class Plural
{
    public static string Of(int count, string one, string? many = null) =>
        $"{count.ToString("N0", CultureInfo.InvariantCulture)} {(count == 1 ? one : many ?? one + "s")}";
}
