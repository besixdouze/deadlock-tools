using DeadlockTools.Core.Audio;
using NUnit.Framework;

namespace DeadlockTools.Tests;

/// <summary>File names as the game has them; no sound and no subtitle of the game is in here.</summary>
public class SoundRulesTests
{
    private const int Many = 40;

    private static readonly Dictionary<string, string> Heroes = new()
    {
        ["atlas"] = "Abrams",
        ["shiv"] = "Shiv",
        ["dynamo"] = "Dynamo",
    };

    [TestCase("sounds/vo/haze/haze_kill_shiv_01.vsnd", "haze", "", "haze_kill_shiv_01")]
    [TestCase("sounds/vo/haze/ping/haze_ping_careful.vsnd", "haze", "ping", "haze_ping_careful")]
    [TestCase("sounds/vo/announcer/female_patron/patron_female_match_start_01.vsnd", "announcer/female_patron", "", "patron_female_match_start_01")]
    [TestCase("sounds/vo/shopkeeper/shopkeeper_hotdog_buy_gun_01.vsnd", "shopkeeper", "", "shopkeeper_hotdog_buy_gun_01")]
    [TestCase("sounds/vo/seasonal/newscaster_seasonal_haze_unlock.vsnd", "seasonal", "", "newscaster_seasonal_haze_unlock")]
    [TestCase("sounds/weapons/dynamo/reload/clip_in_1.vsnd", "dynamo", "reload", "clip_in_1")]
    [TestCase("sounds/player/footsteps/shiv/ult_transform/step_01.vsnd", "shiv", "ult_transform", "step_01")]
    public void APathSaysWhoseSoundItIs(string path, string speaker, string folder, string name)
    {
        var place = SoundRules.Place(path)!;
        Assert.That((place.Speaker, place.Folder, place.Name), Is.EqualTo((speaker, folder, name)));
    }

    [TestCase("sounds/ambient/hideout/wind.vsnd")]
    [TestCase("sounds/music/match_intro/a.vsnd")]
    [TestCase("sounds/abilities/loose.vsnd")]
    public void WhatBelongsToNobodyIsLeftOut(string path) => Assert.That(SoundRules.Place(path), Is.Null);

    [TestCase("haze_kill_shiv_01", Many, SoundGroup.Kills)]
    [TestCase("haze_melee_kill_03", Many, SoundGroup.Kills)]
    [TestCase("haze_killstreak_high_01", Many, SoundGroup.Kills)]
    [TestCase("haze_match_start_atlas_haze_convo01_02", 1, SoundGroup.Conversations)]
    [TestCase("haze_use_power4_02", Many, SoundGroup.Abilities)]
    [TestCase("haze_desperation_power1_01", Many, SoundGroup.Abilities)]
    [TestCase("haze_ally_dynamo_big_blackhole_01", Many, SoundGroup.OtherHeroes)]
    [TestCase("haze_ally_atlas_big_ult_01", Many, SoundGroup.OtherHeroes)]
    [TestCase("haze_use_echo_shard_01", Many, SoundGroup.Items)]
    [TestCase("haze_use_ability_refresher_01", Many, SoundGroup.Items)]
    [TestCase("haze_t2_shop_reminder_01", Many, SoundGroup.Items)]
    [TestCase("haze_unselect_04", Many, SoundGroup.Menus)]
    [TestCase("haze_close_call_04", Many, SoundGroup.Match)]
    // Only one hero has a hook to use, and only one a storm cloud: those are their abilities, not items or the match.
    [TestCase("haze_use_hook_01", 1, SoundGroup.Abilities)]
    [TestCase("haze_storm_cloud_1_survives_01", 1, SoundGroup.Abilities)]
    // A second form's lines say so first.
    [TestCase("haze_wolf_killstreak_start_01", 1, SoundGroup.Kills)]
    [TestCase("haze_henry_use_power1_01", 1, SoundGroup.Abilities)]
    public void TheNameSaysWhatALineIsFor(string name, int speakers, SoundGroup expected) =>
        Assert.That(SoundRules.GroupOf(new SoundPlace("haze", "", name, null), speakers), Is.EqualTo(expected));

    [Test]
    public void FoldersComeBeforeNames()
    {
        Assert.That(SoundRules.GroupOf(new SoundPlace("haze", "ping", "haze_ping_kill_shiv", null), Many), Is.EqualTo(SoundGroup.Pings));
        Assert.That(SoundRules.GroupOf(new SoundPlace("haze", "emote", "haze_pain_big_01", null), Many), Is.EqualTo(SoundGroup.Efforts));
        Assert.That(SoundRules.GroupOf(new SoundPlace("haze", "", "haze_kill_01", "Ability"), Many), Is.EqualTo(SoundGroup.Effects));
    }

    [TestCase("haze_kill_shiv_01", "Kill Shiv")]
    [TestCase("haze_kill_atlas_02_alt_01", "Kill Abrams")]
    [TestCase("haze_kill_anyhero_09_alt_01", "Kill any hero")]
    [TestCase("haze_use_power1_01", "Use power 1")]
    [TestCase("haze_use_power4_on_atlas_01", "Use power 4 on Abrams")]
    [TestCase("haze_use_power4_01-imported", "Use power 4")]
    [TestCase("haze_select_02_a", "Select")]
    [TestCase("haze_t1_shop_reminder_01", "T1 shop reminder")]
    public void TitlesAreMadeFromTheName(string name, string expected) =>
        Assert.That(SoundRules.TitleOf(new SoundPlace("haze", "", name, null), Heroes), Is.EqualTo(expected));

    [TestCase("reload", "clip_in_1", "Weapon: reload clip in 1", "weapon_reload_clip_in_1")]
    [TestCase("reload", "reload_end", "Weapon: reload end", "weapon_reload_reload_end")]
    [TestCase("", "dynamo_weapon_fire_06", "Weapon: fire 06", "weapon_dynamo_weapon_fire_06")]
    [TestCase("beam", "dynamo_wpn_beam_lp", "Weapon: beam loop", "weapon_beam_dynamo_wpn_beam_lp")]
    public void EffectsTakeTheirFoldersIntoTheName(string folder, string name, string title, string file)
    {
        var place = new SoundPlace("dynamo", folder, name, "Weapon");
        Assert.That(SoundRules.TitleOf(place, Heroes, new HashSet<string> { "dynamo" }), Is.EqualTo(title));
        Assert.That(SoundRules.FileNameOf(place), Is.EqualTo(file));
    }

    [Test]
    public void SubtitlesFindTheirFiles()
    {
        var text = SoundRules.MatchText(
            ["a_kill_b_01", "a_kill_b_01_alt_01", "a_select_02", "a_silent"],
            new Dictionary<string, string>
            {
                ["a_kill_b_01_hero_3d"] = "First.  Second.",
                ["A_Kill_B_01_alt_01_hero_3d"] = "Other",
                ["a_select_02"] = "Bare",
                ["a_select_02_alt_01_hero_3d"] = "A recording that did not ship",
                ["a_unknown_01_hero_3d"] = "Nobody",
            });
        Assert.That(text, Is.EquivalentTo(new Dictionary<string, string>
        {
            ["a_kill_b_01"] = "First. Second.",
            ["a_kill_b_01_alt_01"] = "Other",
            ["a_select_02"] = "Bare",
        }));
    }

    [Test]
    public void ConversationsHaveEverybodysLinesInOrder()
    {
        var lines = new[]
        {
            Talk("haze", "haze_match_start_atlas_haze_convo01_02"),
            Talk("haze", "haze_match_start_atlas_haze_convo01_02_alt_01"),
            Talk("haze", "haze_match_start_atlas_haze_convo02_01"),
            Talk("atlas", "atlas_match_start_atlas_haze_convo01_01"),
            Talk("atlas", "atlas_match_start_atlas_haze_convo01_10"),
            Talk("atlas", "atlas_match_start_atlas_shiv_convo01_01"),
        };

        var found = SoundRules.Conversations("haze", lines, id => Heroes.GetValueOrDefault(id, "Haze"));
        Assert.That(found.Select(static c => c.Title), Is.EqualTo(new[] { "With Abrams, 1", "Alone, 1" }));
        Assert.That(found[0].Lines.Select(static l => l.Speaker), Is.EqualTo(new[] { "atlas", "haze", "haze", "atlas" }));
        Assert.That(found[0].Script.Select(static l => l.FileName), Is.EqualTo(new[]
        {
            "atlas_match_start_atlas_haze_convo01_01", "haze_match_start_atlas_haze_convo01_02", "atlas_match_start_atlas_haze_convo01_10",
        }), "the second recording of a line is not played after the first");
    }

    [TestCase("kills", SoundGroup.Kills)]
    [TestCase("Items and shop", SoundGroup.Items)]
    [TestCase("moods", SoundGroup.Menus)]
    [TestCase("effects", SoundGroup.Effects)]
    [TestCase("nonsense", null)]
    public void GroupsCanBeTyped(string text, SoundGroup? expected) => Assert.That(SoundRules.ParseGroup(text), Is.EqualTo(expected));

    [Test]
    public void AWavFileHoldsTheSamples()
    {
        var wav = new PcmSound(44100, 2, [1, -1, short.MaxValue, short.MinValue]).ToWav();
        Assert.That(wav, Has.Length.EqualTo(44 + 8));
        Assert.That(BitConverter.ToInt32(wav, 4), Is.EqualTo(wav.Length - 8));
        Assert.That((BitConverter.ToInt16(wav, 22), BitConverter.ToInt32(wav, 24), BitConverter.ToInt32(wav, 28), BitConverter.ToInt32(wav, 40)), Is.EqualTo(((short)2, 44100, 176400, 8)));
        Assert.That(BitConverter.ToInt16(wav, 50), Is.EqualTo(short.MinValue));
        Assert.That((PcmSound.ToSample(1.4f), PcmSound.ToSample(-1.4f), PcmSound.ToSample(0)), Is.EqualTo((short.MaxValue, short.MinValue, (short)0)), "louder than full scale is cut, not wrapped");
    }

    [Test]
    public void TheListNamesWhatIsInTheFolder()
    {
        var folder = Directory.CreateTempSubdirectory("dt-sounds-").FullName;
        try
        {
            var kill = new SoundLine("p1", "haze", SoundGroup.Kills, "Kill Shiv", "Well, \"well\".", "haze_kill_shiv_01");
            var other = kill with { FileName = "haze_kill_shiv_02" };
            Directory.CreateDirectory(SoundExport.GroupFolder(folder, kill));
            File.WriteAllBytes(Path.Combine(SoundExport.GroupFolder(folder, kill), "haze_kill_shiv_01.mp3"), []);
            Assert.That(SoundExport.List(folder, [kill, other]), Is.EqualTo("File,Group,About,Text\r\nKills\\haze_kill_shiv_01.mp3,Kills,Kill Shiv,\"Well, \"\"well\"\".\"\r\n"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static SoundLine Talk(string speaker, string name) =>
        new(name, speaker, SoundGroup.Conversations, "", null, name, SoundRules.ConversationOf(SoundRules.Rest(new SoundPlace(speaker, "", name, null))));
}
