using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using DeadlockTools.Core.Game;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>
/// Deadlock's own interface fonts, read from the user's install while the app runs (they belong to Valve: never
/// committed, bundled or installed). The game's Panorama CSS defines <c>block: VALVEPulp</c> for titles and big
/// numbers and <c>oracle: VALVEOracle</c> for everything else; the files sit in <c>game/citadel/panorama/fonts</c>.
/// Each file is read once, read-only, into memory, so no handle stays open in the game folder. Until they load,
/// and when they are missing, the theme's bundled fallback stays in use.
/// </summary>
public sealed class GameFonts(ILogger logger)
{
    /// <summary>The collection's key: theme font families name it as <c>fonts:game#Family</c>.</summary>
    public static readonly Uri CollectionKey = new("fonts:game", UriKind.Absolute);

    /// <summary>Typographic family names inside the game's files (name table, ID 16).</summary>
    public const string BlockFamily = "VALVE Pulp";
    public const string OracleFamily = "VALVE Oracle";

    private readonly GameFontCollection collection = new(CollectionKey);
    private string? loadedFrom;
    private bool registered;

    /// <summary>Set to 0 to leave the game's fonts unloaded, to check the interface in the bundled fallback.</summary>
    public const string SkipVariable = "DEADLOCK_TOOLS_GAME_FONTS";

    public bool BlockLoaded { get; private set; }
    public bool OracleLoaded { get; private set; }

    /// <summary>Where the game keeps its interface fonts.</summary>
    public static string FontFolder(GameInstall install) => Path.Combine(install.ContentFolder, "panorama", "fonts");

    /// <summary>
    /// Loads the VALVE fonts from the install, once per folder, and points the theme's font keys at them. Must run
    /// on the interface thread after Avalonia's platform is up. Returns whether anything new loaded.
    /// </summary>
    public bool Load(GameInstall install)
    {
        if (Environment.GetEnvironmentVariable(SkipVariable) == "0")
        {
            logger.LogInformation("Fonts: {Variable}=0, the bundled fallback stays", SkipVariable);
            return false;
        }

        var folder = FontFolder(install);
        if (string.Equals(folder, loadedFrom, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        loadedFrom = folder;
        if (!Directory.Exists(folder))
        {
            logger.LogWarning("Fonts: {Folder} does not exist; the fallback font stays", folder);
            return false;
        }

        var started = System.Diagnostics.Stopwatch.StartNew();
        var added = 0;
        // VALVE Pulp and VALVE Oracle only (not the Thai cut, the Jost copy or the CJK fonts).
        foreach (var file in Directory.EnumerateFiles(folder, "valve*.ttf")
                     .Where(static f => !Path.GetFileName(f).StartsWith("valveoraclethai", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var stream = new MemoryStream(File.ReadAllBytes(file));
                if (collection.TryAddGlyphTypeface(stream, out var typeface))
                {
                    added++;
                    logger.LogDebug("Fonts: {File} is {Family} ({Typographic}) {Weight} {Style}", Path.GetFileName(file),
                        typeface.FamilyName, typeface.TypographicFamilyName, typeface.Weight, typeface.Style);
                }
                else
                {
                    logger.LogWarning("Fonts: {File} could not be read as a font", file);
                }
            }
            catch (IOException e)
            {
                logger.LogWarning(e, "Fonts: could not read {File}", file);
            }
            catch (UnauthorizedAccessException e)
            {
                logger.LogWarning(e, "Fonts: could not read {File}", file);
            }
        }

        if (added > 0 && !registered)
        {
            FontManager.Current.AddFontCollection(collection);
            registered = true;
        }

        BlockLoaded = Has(BlockFamily, FontWeight.Bold);
        OracleLoaded = Has(OracleFamily, FontWeight.Medium);
        logger.LogInformation("Fonts: {Count} files from {Folder} in {Ms} ms; {Block} {BlockState}, {Oracle} {OracleState}",
            added, folder, started.ElapsedMilliseconds, BlockFamily, BlockLoaded ? "loaded" : "missing",
            OracleFamily, OracleLoaded ? "loaded" : "missing");
        Apply();
        return added > 0;
    }

    private bool Has(string family, FontWeight weight) =>
        collection.TryGetGlyphTypeface(family, FontStyle.Normal, weight, FontStretch.Normal, out var typeface) &&
        (string.Equals(typeface.TypographicFamilyName, family, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(typeface.FamilyName, family, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Points the theme's font keys at the game fonts that loaded, the bundled fallback after them. New family names
    /// rather than new values for the old ones, so no text keeps a typeface Avalonia cached before the fonts arrived.
    /// </summary>
    private void Apply()
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        var fallback = app.FindResource(Theme.FontKeys.Fallback) as string ?? "$Default";
        if (OracleLoaded)
        {
            var oracle = new FontFamily($"{CollectionKey}#{OracleFamily}, {fallback}");
            app.Resources[Theme.FontKeys.Ui] = oracle;
            app.Resources[Theme.FontKeys.FluentControls] = oracle;
        }

        if (BlockLoaded)
        {
            app.Resources[Theme.FontKeys.Block] = new FontFamily($"{CollectionKey}#{BlockFamily}, {fallback}");
        }
    }

    /// <summary>A font collection filled from streams, for files outside the app's own resources.</summary>
    private sealed class GameFontCollection(Uri key) : FontCollectionBase
    {
        public override Uri Key { get; } = key;
    }
}
