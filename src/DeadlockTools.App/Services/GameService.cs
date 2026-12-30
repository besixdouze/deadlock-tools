using System.Data.Common;
using DeadlockTools.Core;
using DeadlockTools.Core.Audio;
using DeadlockTools.Core.Cache;
using DeadlockTools.Core.Clips;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Core.Images;
using DeadlockTools.Core.Index;
using DeadlockTools.Core.Maps;
using DeadlockTools.Core.Props;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Audio;
using DeadlockTools.Source2.Heroes;
using DeadlockTools.Source2.Index;
using DeadlockTools.Source2.Maps;
using DeadlockTools.Source2.Props;
using DeadlockTools.Source2.Textures;
using DeadlockTools.Source2.Vpk;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>Where the game stands: found and open, or why not.</summary>
public sealed record GameState(GameInstall? Install, OverridesChoice? Overrides, string? Problem)
{
    public bool IsOpen => Install is not null && Problem is null;

    public BuildStatus? Build => Install is not null && Overrides?.File is { LastTestedBuild: > 0 } file
        ? Compatibility.Compare(Install.Build, file.LastTestedBuild)
        : null;
}

/// <summary>Everything one speaker has to say, and the conversations with what the others say in them.</summary>
public sealed record SpeakerSounds(Speaker Speaker, IReadOnlyList<SoundLine> Lines, IReadOnlyList<SoundConversation> Conversations)
{
    public IReadOnlyList<SoundLine> WithReplies => [.. Lines, .. Conversations.SelectMany(static c => c.Lines).Where(l => l.Speaker != Speaker.Id)];
}

/// <summary>What a scan of the game files found.</summary>
/// <param name="Latest">This scan.</param>
/// <param name="LastChange">The last scan that found a change (the last patch), which may be this one; null when none did.</param>
/// <param name="FailedHeroes">Released heroes the index could not read, with the reason.</param>
public sealed record IndexReport(IndexDiff Latest, IndexDiff? LastChange, int Heroes, int Released, IReadOnlyList<IndexedHero> FailedHeroes);

/// <summary>
/// The game files for browsing: one read-only session, used by one task at a time on a worker thread, so the
/// interface thread never waits on the archive. Exports open their own session (<see cref="ExportQueue"/>).
/// </summary>
public sealed class GameService(ILoggerFactory loggers, ImageCache imageCache) : IDisposable
{
    /// <summary>Card images are 280 x 380 in the game; decoding at full height keeps them sharp at 200 %.</summary>
    public const int PortraitHeight = 380;

    /// <summary>Background art height: sharp on a 1440-pixel-tall hero page (a 1080p screen at 150% or a 1440p one).</summary>
    public const int BackgroundHeight = 1440;

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ILogger logger = loggers.CreateLogger("game");
    private GameSession? session;
    private HeroCatalog? catalog;
    private PropCatalog? props;
    private MapCatalog? maps;
    private SoundCatalog? sounds;
    private PanoramaImages? panorama;

    public GameState State { get; private set; } = new(null, null, "The game has not been looked for yet.");

    public event EventHandler<GameState>? StateChanged;

    /// <summary>Finds the game (the given folder, else through Steam), opens it and loads the overrides.</summary>
    public async Task<GameState> OpenAsync(string? folder, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CloseSession();
            var state = await Task.Run(() => Open(folder, ct), ct).ConfigureAwait(false);
            State = state;
        }
        finally
        {
            gate.Release();
        }

        StateChanged?.Invoke(this, State);
        return State;
    }

    /// <summary>Checks a folder the user picked without opening it.</summary>
    public static Result<GameInstall> Validate(string folder) => new SteamGameLocator().Validate(folder);

    /// <summary>The install Steam lists, without opening it.</summary>
    public static Task<GameInstall?> DetectAsync(CancellationToken ct) => Task.Run(() => new SteamGameLocator().Detect(), ct);

    private GameState Open(string? folder, CancellationToken ct)
    {
        var locator = new SteamGameLocator();
        GameInstall? install;
        if (folder is { Length: > 0 })
        {
            var result = locator.Validate(folder);
            if (!result.IsSuccess)
            {
                return new GameState(null, null, result.Error);
            }

            install = result.Value;
        }
        else
        {
            install = locator.Detect();
            if (install is null)
            {
                return new GameState(null, null, $"Steam does not list Deadlock (app {SteamInf.AppId}) in any library. Choose the game folder in Settings.");
            }
        }

        ct.ThrowIfCancellationRequested();
        var overrides = LoadOverrides(ct);
        try
        {
            session = GameSession.Open(install!, loggers.CreateLogger("vrf"));
            catalog = new HeroCatalog(session, overrides.File);
            props = new PropCatalog(session, overrides.File);
            UseIndex(props);
            maps = new MapCatalog(session);
            sounds = new SoundCatalog(session, overrides.File);
            panorama = new PanoramaImages(session);
            logger.LogInformation("Opened {Folder}, build {Build}", install!.InstallFolder, install.Build);
            return new GameState(install, overrides, null);
        }
        catch (AssetFailureException e)
        {
            logger.LogError(e, "Could not open the game at {Folder}", install!.InstallFolder);
            CloseSession();
            return new GameState(install, overrides, $"{FailureKinds.Describe(e.Kind)}: {e.Message}");
        }
    }

    private OverridesChoice LoadOverrides(CancellationToken ct)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"{Branding.ExeName}/{Branding.AppVersion}");
        var provider = new OverridesProvider(http, OverridesProvider.ConfiguredUrl, Branding.DataFolder, OverridesFile.BundledPath);
        var choice = provider.LoadAsync(allowDownload: true, ct).GetAwaiter().GetResult();
        foreach (var note in choice.Notes)
        {
            // No "Overrides:" in front: every note names them itself, and the log line already says "game".
            logger.LogInformation("{Note}", note);
        }

        return choice;
    }

    public Task<IReadOnlyList<HeroSummary>> ListHeroesAsync(CancellationToken ct) =>
        RunAsync(c =>
        {
            var heroes = c.List();
            if (c.ArtProblem is { } problem)
            {
                // Pages fall back to plain cards and the name in the block font; the reason goes in the log.
                logger.LogWarning("{Problem}", problem);
            }

            return heroes;
        }, ct);

    /// <summary>
    /// Brings the asset index (<see cref="IndexStore.DefaultPath"/>) up to date with the open game and says what the
    /// last patch changed. It opens its own read-only session, so browsing does not wait for it.
    /// </summary>
    public async Task<IndexReport> RefreshIndexAsync(IProgress<JobProgress> progress, CancellationToken ct)
    {
        var state = State;
        if (!state.IsOpen)
        {
            throw new InvalidOperationException(state.Problem ?? "The game is not open.");
        }

        var (report, indexed) = await Task.Run(() =>
        {
            using var indexSession = GameSession.Open(state.Install!, loggers.CreateLogger("vrf"));
            using var store = IndexStore.Open(IndexStore.DefaultPath);
            var diff = new AssetIndex(indexSession, store, state.Overrides?.File).Refresh(progress, ct);
            var heroes = store.LoadHeroes().Values.ToList();
            logger.LogInformation("Index: build {Build}, {Files} files, {Changes} changed, {Heroes} heroes read again, {Seconds:0.0} s",
                diff.ToBuild, diff.EntryCount, diff.Changes.Count, diff.HeroesReindexed, diff.Elapsed.TotalSeconds);
            return (new IndexReport(diff, store.LastChangedDiff(), heroes.Count, heroes.Count(static h => h.Released),
                [.. heroes.Where(static h => h.Released && h.Error is not null).OrderBy(static h => h.Name, StringComparer.CurrentCultureIgnoreCase)]), heroes);
        }, ct).ConfigureAwait(false);
        await RunAsync(() => props, p =>
        {
            p.UseIndex(indexed);
            return true;
        }, ct).ConfigureAwait(false);
        return report;
    }

    /// <summary>What heroes carry, as the last scan found it, so the Props page has it from the start. The scan of this start brings it up to date.</summary>
    private void UseIndex(PropCatalog catalog)
    {
        try
        {
            using var store = IndexStore.Open(IndexStore.DefaultPath);
            catalog.UseIndex(store.LoadHeroes().Values);
        }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException)
        {
            // The scan says what is wrong with the index, on Home.
            logger.LogWarning(e, "The index could not be read; what heroes carry is listed after the scan");
        }
    }

    public Task<HeroDetail> LoadHeroAsync(string heroId, CancellationToken ct) =>
        RunAsync(c => c.Load(heroId, ct), ct);

    public Task<IReadOnlyList<PropSummary>> ListPropsAsync(CancellationToken ct) => RunAsync(() => props, static p => p.List(), ct);

    /// <summary>A prop as the hero page takes it.</summary>
    public Task<HeroDetail> LoadPropAsync(string id, CancellationToken ct) => RunAsync(() => props, p => p.Load(id, ct), ct);

    /// <summary>The clip a prop's picture is taken in, so a creature stands instead of holding the pose it was rigged in. Null for things that do not move, or not without a hero.</summary>
    public Task<string?> PropPoseAsync(PropSummary prop, CancellationToken ct) => prop.CutOut is not null || prop.Kind is PropKind.Scenery or PropKind.Buildings
        ? Task.FromResult<string?>(null)
        : RunAsync(() => props, p => StartClip.Choose(p.Load(prop, ct).Clips, null)?.Path, ct);

    public Task<IReadOnlyList<MapSummary>> ListMapsAsync(CancellationToken ct) => RunAsync(() => maps, static m => m.List(), ct);

    /// <summary>The game's minimap of a map, or null when it has none.</summary>
    public Task<MapOverview?> ReadMapOverviewAsync(MapSummary map, CancellationToken ct) => RunAsync(() => maps, m => m.Overview(map), ct);

    /// <summary>Who has voice lines and sounds. The first call reads their names and the subtitles, about a second.</summary>
    public Task<IReadOnlyList<Speaker>> ListSpeakersAsync(CancellationToken ct) => RunAsync(() => sounds, s =>
    {
        var speakers = s.Speakers();
        if (!s.HasText)
        {
            logger.LogWarning("The game's subtitles ({File}) were not found: voice lines show no text", SoundCatalog.TextFile);
        }

        return speakers;
    }, ct);

    public Task<SpeakerSounds> LoadSpeakerAsync(Speaker speaker, CancellationToken ct) =>
        RunAsync(() => sounds, s => new SpeakerSounds(speaker, s.Lines(speaker), s.Conversations(speaker)), ct);

    /// <summary>How long sounds are, in their order. 0 for one that holds nothing to play, or cannot be read.</summary>
    public Task<double[]> ReadSoundSecondsAsync(IReadOnlyList<string> paths, CancellationToken ct) => RunAsync(() => session, s => paths.Select(path =>
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            return SoundReader.ReadSeconds(s, path);
        }
        catch (AssetFailureException e)
        {
            logger.LogWarning("{Problem}", e.Message);
            return 0;
        }
    }).ToArray(), ct);

    /// <summary>A sound ready to play.</summary>
    public async Task<PcmSound> ReadSoundAsync(string path, CancellationToken ct)
    {
        var stored = await RunAsync(() => session, s => SoundReader.Read(s, path), ct).ConfigureAwait(false);
        return await Task.Run(() => SoundReader.Decode(stored, path), ct).ConfigureAwait(false);
    }

    /// <summary>Writes sounds into the export folder. It opens its own read-only session, so listening goes on meanwhile.</summary>
    public Task<SoundExportResult> ExportSoundsAsync(SpeakerSounds of, IReadOnlyList<SoundLine> lines, string exportFolder, SoundFormat format, IProgress<JobProgress> progress, CancellationToken ct)
    {
        var install = State.IsOpen ? State.Install! : throw new InvalidOperationException(State.Problem ?? "The game is not open.");
        return Task.Run(() =>
        {
            using var own = GameSession.Open(install, loggers.CreateLogger("vrf"));
            var result = new SoundExporter(own).Export(of.Speaker, lines, of.WithReplies, exportFolder, format, progress, ct);
            foreach (var problem in result.Problems)
            {
                logger.LogWarning("{Problem}", problem);
            }

            logger.LogInformation("Exported {Count} sounds of {Speaker} to {Folder}", result.Written, of.Speaker.Name, result.Folder);
            return result;
        }, ct);
    }

    /// <summary>The checksum the game's archive holds for a model: a patch that changes the model changes it.</summary>
    public Task<uint?> ModelChecksumAsync(string modelPath, CancellationToken ct) => RunAsync(() => session, s => s.CompiledChecksum(modelPath), ct);

    /// <summary>The same for many models at once, in their order.</summary>
    public Task<uint?[]> ModelChecksumsAsync(IReadOnlyList<string> modelPaths, CancellationToken ct) =>
        RunAsync(() => session, s => modelPaths.Select(s.CompiledChecksum).ToArray(), ct);

    /// <summary>Whether Deadlock itself runs now. Work that can wait does, so the game keeps the graphics card.</summary>
    public static bool IsDeadlockRunning()
    {
        var running = System.Diagnostics.Process.GetProcessesByName("deadlock");
        foreach (var process in running)
        {
            process.Dispose();
        }

        return running.Length > 0;
    }

    public string? DefaultClipOverride(string heroId) => catalog?.DefaultClipOverride(heroId);

    public bool IsHidden(string heroId) => catalog?.IsHidden(heroId) ?? false;

    /// <summary>
    /// A hero's card image as PNG: from the cache when the game's copy has not changed, else decoded and cached.
    /// Null when the hero has none.
    /// </summary>
    public Task<byte[]?> ReadPortraitAsync(HeroSummary hero, CancellationToken ct) =>
        ReadImageAsync(hero, hero.CardImage, PortraitHeight, "card image", ct);

    /// <summary>
    /// A hero's background art as PNG, scaled to <see cref="BackgroundHeight"/> (the game's are 4096 x 2312, 37 MB
    /// each, so they are decoded once per game build and cached). Null when the hero has none.
    /// </summary>
    public Task<byte[]?> ReadBackgroundAsync(HeroSummary hero, CancellationToken ct) =>
        ReadImageAsync(hero, hero.BackgroundImage, BackgroundHeight, "background art", ct);

    /// <summary>A hero's hand-lettered name as vector paths. Null when the hero has none.</summary>
    /// <exception cref="AssetFailureException">The file is missing or uses SVG the app does not draw.</exception>
    public async Task<VectorGraphic?> ReadNameGraphicAsync(HeroSummary hero, CancellationToken ct)
    {
        if (hero.NameImage is null)
        {
            return null;
        }

        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var source = panorama ?? throw new InvalidOperationException("The game is not open.");
            return await Task.Run(() => source.ReadVector(hero.NameImage), ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<byte[]?> ReadImageAsync(HeroSummary hero, string? path, int height, string what, CancellationToken ct)
    {
        if (path is null)
        {
            return null;
        }

        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var source = panorama ?? throw new InvalidOperationException("The game is not open.");
                if (source.Checksum(path) is not { } checksum)
                {
                    logger.LogWarning("{Hero}: {What} {Path} is not in the game files", hero.Id, what, path);
                    return null;
                }

                // The path is part of the key: a hero's card and background share its id and size class.
                var key = ImageCache.Key($"{hero.Id}-{Path.GetFileNameWithoutExtension(path)}", checksum, height);
                if (ImageCacheRead(key) is { } cached)
                {
                    return cached;
                }

                ct.ThrowIfCancellationRequested();
                var started = System.Diagnostics.Stopwatch.StartNew();
                var png = source.ReadPng(path, height);
                ImageCacheWrite(key, png);
                logger.LogInformation("{Hero}: decoded {What} in {Ms} ms", hero.Id, what, started.ElapsedMilliseconds);
                return png;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private byte[]? ImageCacheRead(string key)
    {
        try
        {
            return imageCache.TryRead(key);
        }
        catch (IOException e)
        {
            logger.LogWarning(e, "Image cache read failed for {Key}", key);
            return null;
        }
    }

    private void ImageCacheWrite(string key, byte[] png)
    {
        try
        {
            imageCache.Write(key, png);
        }
        catch (IOException e)
        {
            // The image still shows; it is decoded again next time.
            logger.LogWarning(e, "Image cache write failed for {Key}", key);
        }
    }

    private Task<T> RunAsync<T>(Func<HeroCatalog, T> work, CancellationToken ct) => RunAsync(() => catalog, work, ct);

    /// <param name="source">Read once this task has the session to itself: opening the game again replaces it.</param>
    private async Task<T> RunAsync<TSource, T>(Func<TSource?> source, Func<TSource, T> work, CancellationToken ct)
        where TSource : class
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var c = source() ?? throw new AssetFailureException(FailureKind.GameNotFound, "game", State.Problem ?? "The game is not open.");
            return await Task.Run(() => work(c), ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private void CloseSession()
    {
        catalog = null;
        props = null;
        maps = null;
        sounds = null;
        panorama = null;
        session?.Dispose();
        session = null;
    }

    public void Dispose()
    {
        gate.Wait();
        try
        {
            CloseSession();
        }
        finally
        {
            gate.Release();
            gate.Dispose();
        }
    }
}
