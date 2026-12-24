using DeadlockTools.Core.Blender;
using DeadlockTools.Core.Cache;
using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Settings;
using NUnit.Framework;

namespace DeadlockTools.Tests;

public class ImageCacheTests
{
    private string folder = "";

    [SetUp]
    public void MakeFolder() => folder = Path.Combine(Path.GetTempPath(), $"dt-cache-test-{Guid.NewGuid():N}");

    [TearDown]
    public void RemoveFolder()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public void WrittenImagesReadBack()
    {
        var cache = new ImageCache(folder, 1024);
        cache.Write("hero_haze-1-256", [1, 2, 3]);

        Assert.That(cache.TryRead("hero_haze-1-256"), Is.EqualTo(new byte[] { 1, 2, 3 }));
        Assert.That(cache.TryRead("hero_haze-2-256"), Is.Null, "a new checksum is a new key");
    }

    [Test]
    public void KeysCarryTheChecksumAndAreFileSafe() =>
        Assert.That(ImageCache.Key("hero/Haze:1", 0xABCDEF, 256), Is.EqualTo("hero_haze_1-00abcdef-256"));

    [Test]
    public void TrimDropsTheLeastRecentlyUsedFirst()
    {
        var cache = new ImageCache(folder, 1024);
        cache.Write("old", new byte[400]);
        cache.Write("used", new byte[400]);
        File.SetLastWriteTimeUtc(Path.Combine(folder, "old.png"), DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(Path.Combine(folder, "used.png"), DateTime.UtcNow.AddHours(-1));
        Assert.That(cache.TryRead("used"), Is.Not.Null, "reading marks it used now");

        cache.Write("new", new byte[400]);

        Assert.That(cache.TryRead("old"), Is.Null);
        Assert.That(cache.TryRead("used"), Is.Not.Null);
        Assert.That(cache.TryRead("new"), Is.Not.Null);
        Assert.That(cache.SizeBytes(), Is.LessThanOrEqualTo(1024));
    }

    [Test]
    public void WebPKeysKeepTheirNameAndAreFoundAgain()
    {
        var cache = new ImageCache(folder, 1024);
        cache.Write("prop2-crate-1.webp", [1, 2]);
        cache.Write("prop2-barrel-1", [3]);
        cache.Write("map1-midtown-1.-6_-6_12.webp", [4]);

        Assert.That(File.Exists(Path.Combine(folder, "prop2-crate-1.webp")));
        Assert.That(File.Exists(Path.Combine(folder, "prop2-barrel-1.png")));
        Assert.That(cache.Keys("prop"), Is.EquivalentTo(new[] { "prop2-crate-1.webp", "prop2-barrel-1" }));
        Assert.That(cache.Contains("prop2-barrel-1"));
        Assert.That(cache.TryRead(cache.Keys("map1-midtown-1.").Single()), Is.EqualTo(new byte[] { 4 }));
    }

    [Test]
    public void RoomFollowsWhatIsWrittenAndRemoved()
    {
        var cache = new ImageCache(folder, 1000);
        Assert.That(cache.Room, Is.EqualTo(1000));
        cache.Write("a", new byte[300]);
        cache.Write("a", new byte[200]);
        cache.Write("b.webp", new byte[100]);
        Assert.That(cache.Room, Is.EqualTo(700));

        cache.Remove("a");
        cache.Remove("never there");
        Assert.That(cache.Room, Is.EqualTo(900));
        Assert.That(cache.Contains("a"), Is.False);
        Assert.That(new ImageCache(folder, 1000).Room, Is.EqualTo(900), "a new one counts the folder");
    }

    [Test]
    public void AFullCacheIsTrimmedWithSomeRoomLeft()
    {
        var cache = new ImageCache(folder, 1000);
        for (var i = 0; i < 11; i++)
        {
            cache.Write($"p{i}", new byte[100]);
        }

        Assert.That(cache.Room, Is.EqualTo(100));
        Assert.That(cache.SizeBytes(), Is.EqualTo(900));
    }

    [Test]
    public void ClearEmptiesTheCache()
    {
        var cache = new ImageCache(folder, 1024);
        cache.Write("a", [1]);
        cache.Write("b", [2]);
        cache.Clear();
        Assert.That(cache.Count(), Is.Zero);
    }

    [Test]
    public void AMissingFolderIsAnEmptyCache() =>
        Assert.That(new ImageCache(folder, 1024).SizeBytes(), Is.Zero);
}

public class AppSettingsTests
{
    [Test]
    public void RecentHeroesPutTheLatestFirstWithoutRepeats()
    {
        var settings = new AppSettings();
        foreach (var id in new[] { "a", "b", "c", "b", "d", "e", "f", "g" })
        {
            settings = settings.WithRecentHero(id);
        }

        Assert.That(settings.RecentHeroes, Is.EqualTo(new[] { "g", "f", "e", "d", "b", "c" }));
        Assert.That(settings.RecentHeroes, Has.Count.EqualTo(AppSettings.RecentHeroLimit));
    }

    [Test]
    public void SettingsRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dt-settings-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new AppSettings { GameFolder = @"D:\Games\Deadlock", ShowUnreleased = true, SendFrameRate = FrameRateChoice.Switch, FirstRunDone = true }
                .WithRecentHero("hero_haze").WithRecentHero("hero_atlas");
            settings.Save(path);

            Assert.That(File.ReadAllText(path), Does.Contain("\"Switch\""), "the frame rate choice is stored by name");
            var loaded = AppSettings.Load(path, out var problem);
            Assert.That(loaded.RecentHeroes, Is.EqualTo(new[] { "hero_atlas", "hero_haze" }));
            Assert.That(loaded with { RecentHeroes = settings.RecentHeroes }, Is.EqualTo(settings), "the list is compared above; records compare lists by reference");
            Assert.That(problem, Is.Null);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void ExportOptionsRoundTripAndNoClipsStaysNoClips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dt-settings-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new AppSettings
            {
                ClipsOnOpen = null,
                KeepEveryFrame = true,
                ExportStartPose = StartPose.Clip,
                BoneDirection = BoneDirection.Connected,
                PlaceAtCursor = true,
                FitTimeline = false,
                LoopClips = false,
            };
            settings.Save(path);
            var loaded = AppSettings.Load(path, out var problem);
            Assert.That(problem, Is.Null);
            Assert.That(loaded with { RecentHeroes = settings.RecentHeroes }, Is.EqualTo(settings));
            Assert.That(loaded.ImportOptions, Is.EqualTo(new BlenderImportOptions(FrameRateChoice.Ask, BoneDirection.Connected, AtCursor: true, FitTimeline: false)));

            File.WriteAllText(path, "{ \"ClipsOnOpen\": \"Everything\" }");
            Assert.That(AppSettings.Load(path, out _).ClipsOnOpen, Is.EqualTo(ClipPreset.Everything), "stored by name");
            File.WriteAllText(path, "{}");
            var older = AppSettings.Load(path, out _);
            Assert.That((older.ClipsOnOpen, older.LoopClips, older.FitTimeline), Is.EqualTo(((ClipPreset?)ClipPreset.Essentials, true, true)), "a file from before these settings");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void AMissingFileGivesDefaults()
    {
        var settings = AppSettings.Load(Path.Combine(Path.GetTempPath(), $"dt-none-{Guid.NewGuid():N}.json"), out var problem);
        Assert.That(settings, Is.EqualTo(new AppSettings()));
        Assert.That(problem, Is.Null);
        Assert.That(settings.ShowUnreleased, Is.False, "unreleased heroes are behind a filter that is off by default");
    }

    [Test]
    public void ABrokenFileGivesDefaultsAndSaysSo()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dt-broken-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{ not json");
        try
        {
            Assert.That(AppSettings.Load(path, out var problem), Is.EqualTo(new AppSettings()));
            Assert.That(problem, Does.Contain(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
