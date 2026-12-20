using System.Globalization;

namespace DeadlockTools.Core.Game;

/// <summary>Reads game/citadel/steam.inf, a list of <c>Key=Value</c> lines.</summary>
public static class SteamInf
{
    public const int AppId = 1422450;
    public const string ContentRelativePath = @"game\citadel";
    public const string PakDirFileName = "pak01_dir.vpk";
    public const string FileName = "steam.inf";

    public static IReadOnlyDictionary<string, string> Parse(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            values[line[..separator].Trim()] = line[(separator + 1)..].Trim();
        }

        return values;
    }

    public static int? ReadBuild(IReadOnlyDictionary<string, string> values) =>
        values.TryGetValue("ClientVersion", out var text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var build)
            ? build
            : null;
}
