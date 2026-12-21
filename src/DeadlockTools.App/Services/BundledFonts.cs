using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Platform;

namespace DeadlockTools.App.Services;

/// <summary>
/// The fonts the app ships: Jost, by the Jost Project Authors, under the SIL Open Font License 1.1 (the files and
/// their licence are in <c>Assets/Fonts/Jost</c>). The theme uses them until the game's own fonts load
/// (<see cref="GameFonts"/>), when those are missing, and after them for glyphs they lack.
/// </summary>
public static class BundledFonts
{
    /// <summary>The collection's key: the theme names the family as <c>fonts:bundled#Jost*</c>.</summary>
    public static readonly Uri CollectionKey = new("fonts:bundled", UriKind.Absolute);

    /// <summary>Jost's family name inside its files, asterisk included (name table IDs 1 and 16).</summary>
    public const string JostFamily = "Jost*";

    /// <summary>
    /// Adds the bundled fonts to the font manager, for <c>AppBuilder.ConfigureFonts</c>. A missing or unreadable
    /// font is a packaging fault, so it stops the start with the file named rather than leaving the theme without
    /// its fallback.
    /// </summary>
    public static void Register(FontManager fontManager)
    {
        var assembly = typeof(BundledFonts).Assembly.GetName().Name;
        var folder = new Uri($"avares://{assembly}/Assets/Fonts/Jost/");
        var collection = new BundledFontCollection(CollectionKey);
        var added = 0;
        foreach (var asset in AssetLoader.GetAssets(folder, null))
        {
            if (!asset.AbsolutePath.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using var stream = new MemoryStream();
            using (var source = AssetLoader.Open(asset))
            {
                source.CopyTo(stream);
            }

            stream.Position = 0;
            if (!collection.TryAddGlyphTypeface(stream, out _))
            {
                throw new InvalidDataException($"The bundled font {asset} could not be read.");
            }

            added++;
        }

        if (added == 0)
        {
            throw new FileNotFoundException($"No bundled fonts in {folder}.");
        }

        fontManager.AddFontCollection(collection);
    }

    /// <summary>A font collection filled from the app's own resources.</summary>
    private sealed class BundledFontCollection(Uri key) : FontCollectionBase
    {
        public override Uri Key { get; } = key;
    }
}
