using DeadlockTools.Source2.Vpk;
using ValveKeyValue;

namespace DeadlockTools.Source2;

/// <summary>The game's English text, by token. Tokens are compared without case, as the game does.</summary>
internal static class Localization
{
    public const string MainFile = "resource/localization/citadel_main/citadel_main_english.txt";

    /// <summary>Empty when the file is missing; the callers fall back to a name made from the file name.</summary>
    public static Dictionary<string, string> Read(GameSession session, string file)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var stream = session.OpenRaw(file);
        if (stream is null)
        {
            return result;
        }

        KVObject root = KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(stream, new KVSerializerOptions { HasEscapeSequences = true });
        if (!root.TryGetValue("Tokens", out var tokens))
        {
            return result;
        }

        foreach (var (key, value) in tokens.Children)
        {
            if (value.ToString() is { } text && !string.IsNullOrWhiteSpace(text))
            {
                result[key] = text;
            }
        }

        return result;
    }
}
