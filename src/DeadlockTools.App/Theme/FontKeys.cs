namespace DeadlockTools.App.Theme;

/// <summary>
/// The resource keys of the theme's fonts (Tokens.axaml). Styles read them as dynamic resources, because the game's
/// own fonts replace the fallback once the install is found (Services/GameFonts.cs).
/// </summary>
public static class FontKeys
{
    /// <summary>Everything except titles: VALVE Oracle once loaded.</summary>
    public const string Ui = "UiFont";

    /// <summary>Page titles, hero names, big numbers: VALVE Pulp once loaded.</summary>
    public const string Block = "BlockFont";

    /// <summary>Fluent's own key for text in its control templates; kept equal to <see cref="Ui"/>.</summary>
    public const string FluentControls = "ContentControlThemeFontFamily";

    /// <summary>The bundled font names used until the game's fonts load, and after them for missing glyphs.</summary>
    public const string Fallback = "FallbackFontNames";
}
