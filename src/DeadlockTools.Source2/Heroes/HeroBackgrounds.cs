using System.Text;
using System.Text.RegularExpressions;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Source2.Vpk;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockTools.Source2.Heroes;

/// <summary>
/// Which background art each hero gets, as the game itself decides it: heroes.vdata names no background. The
/// stylesheet <c>panorama/styles/hero_backgrounds/hero_background_default.vcss</c> sets
/// <c>#CustomHeroBackground #HeroBackground</c>'s <c>background-image</c> for a default and then once per hero class
/// (<c>.hero_atlas #CustomHeroBackground #HeroBackground { ... abrams_bg_psd.vtex ... }</c>, build 6916). The file
/// names do not follow the hero ids (hero_atlas uses abrams, hero_bookworm patience), so they are read, not guessed.
/// </summary>
internal static partial class HeroBackgrounds
{
    public const string StyleSheet = "panorama/styles/hero_backgrounds/hero_background_default.vcss";

    /// <summary>Per hero id, plus the default for heroes without a rule. Problem says why nothing could be read.</summary>
    public sealed record Map(IReadOnlyDictionary<string, string> ByHero, string? Default, string? Problem);

    public static Map Read(GameSession session)
    {
        string css;
        try
        {
            using var resource = session.LoadCompiled(StyleSheet);
            if (resource.DataBlock is not Panorama panorama)
            {
                return new Map(new Dictionary<string, string>(), null, $"{StyleSheet} is not a Panorama stylesheet any more.");
            }

            css = Encoding.UTF8.GetString(panorama.Data);
        }
        catch (AssetFailureException e)
        {
            return new Map(new Dictionary<string, string>(), null, $"Hero backgrounds unavailable: {e.Message}");
        }

        return Parse(css);
    }

    public static Map Parse(string css)
    {
        var byHero = new Dictionary<string, string>(StringComparer.Ordinal);
        string? fallback = null;
        foreach (Match rule in Rule().Matches(css))
        {
            var heroClass = rule.Groups["hero"].Value;
            var path = rule.Groups["path"].Value.ToLowerInvariant();
            if (heroClass.Length == 0)
            {
                fallback ??= path;
            }
            else
            {
                byHero.TryAdd(heroClass, path);
            }
        }

        return new Map(byHero, fallback, byHero.Count == 0 && fallback is null ? $"{StyleSheet} has no hero background rules any more." : null);
    }

    // [.hero_x ]#CustomHeroBackground #HeroBackground{ ... background-image: url("s2r://panorama/....vtex"); ... }
    [GeneratedRegex("""(?:\.(?<hero>hero_[a-z0-9_]+)\s+)?#CustomHeroBackground\s+#HeroBackground\s*\{[^}]*?background-image:\s*url\(\s*"s2r://(?<path>[^"]+\.vtex)"\s*\)""", RegexOptions.IgnoreCase)]
    private static partial Regex Rule();
}
