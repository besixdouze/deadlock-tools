using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Source2.Vpk;
using ValveKeyValue;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;

namespace DeadlockTools.Source2.Heroes;

/// <summary>Reads hero records from scripts/heroes.vdata and display names from the localization file.</summary>
internal static class HeroRecordReader
{
    public const string HeroesFile = "scripts/heroes.vdata";
    public const string NamesFile = "resource/localization/citadel_gc_hero_names/citadel_gc_hero_names_english.txt";
    public const string HeroKeyPrefix = "hero_";

    public static List<HeroSummary> Read(GameSession session, HeroBackgrounds.Map backgrounds)
    {
        var names = ReadDisplayNames(session);

        using var resource = session.LoadCompiled(HeroesFile);
        if (resource.DataBlock is not BinaryKV3 kv3)
        {
            throw new AssetFailureException(FailureKind.UnsupportedFormat, HeroesFile, $"{HeroesFile} is not a KeyValues3 file any more.");
        }

        var heroes = new List<HeroSummary>();

        foreach (var (key, record) in kv3.Data.Root.Children)
        {
            if (!key.StartsWith(HeroKeyPrefix, StringComparison.Ordinal) || !record.IsCollection)
            {
                continue;
            }

            var localized = names.TryGetValue(key, out var name);
            string? weapon = null;
            if (record.TryGetValue("m_mapBoundAbilities", out var abilities) && abilities.IsCollection)
            {
                weapon = abilities.GetNonEmptyStringProperty("ESlot_Weapon_Primary");
            }

            heroes.Add(new HeroSummary(
                Id: key,
                Name: localized ? name! : key,
                NameIsLocalized: localized,
                ModelPath: record.GetNonEmptyStringProperty("m_strModelName"),
                DevelopmentState: record.GetNonEmptyStringProperty("m_eHeroDevelopmentState"),
                Disabled: record.GetBooleanProperty("m_bDisabled"),
                InDevelopment: record.GetBooleanProperty("m_bInDevelopment"),
                CardImage: Textures.PanoramaImages.ResourcePath(record.GetNonEmptyStringProperty("m_strIconHeroCard")),
                WeaponAbility: weapon,
                NameImage: Textures.PanoramaImages.VectorResourcePath(record.GetNonEmptyStringProperty("m_strLogoImageEnglish")),
                BackgroundImage: backgrounds.ByHero.GetValueOrDefault(key) ?? backgrounds.Default));
        }

        return heroes;
    }

    /// <summary>hero_xxx:n keys of the English hero names file, by hero id. Empty when the file is missing.</summary>
    internal static Dictionary<string, string> ReadDisplayNames(GameSession session)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var stream = session.OpenRaw(NamesFile);
        if (stream is null)
        {
            return result;
        }

        KVObject root = KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(stream);
        if (!root.TryGetValue("Tokens", out var tokens))
        {
            return result;
        }

        foreach (var (key, value) in tokens.Children)
        {
            if (key.StartsWith(HeroKeyPrefix, StringComparison.Ordinal) && key.EndsWith(":n", StringComparison.Ordinal))
            {
                var text = value.ToString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    result[key[..^2]] = text;
                }
            }
        }

        return result;
    }
}
