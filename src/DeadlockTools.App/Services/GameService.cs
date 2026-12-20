using DeadlockTools.Core;
using DeadlockTools.Core.Cache;
using DeadlockTools.Core.Compatibility;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Game;
using DeadlockTools.Core.Heroes;
using DeadlockTools.Source2;
using DeadlockTools.Source2.Heroes;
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

/// <summary>
/// The game files for browsing: one read-only session, used by one task at a time on a worker thread, so the
/// interface thread never waits on the archive. Exports open their own session (<see cref="ExportQueue"/>).
/// </summary>
public sealed class GameService(ILoggerFactory loggers, ImageCache imageCache) : IDisposable
{
    /// <summary>Card images are 280 x 380 in the game; decoding at full height keeps them sharp at 200 %.</summary>
    public const int PortraitHeight = 380;

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ILogger logger = loggers.CreateLogger("game");
    private GameSession? session;
    private HeroCatalog? catalog;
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
            logger.LogInformation("Overrides: {Note}", note);
        }

        return choice;
    }

    public Task<IReadOnlyList<HeroSummary>> ListHeroesAsync(CancellationToken ct) =>
        RunAsync(c => c.List(), ct);

    public Task<HeroDetail> LoadHeroAsync(string heroId, CancellationToken ct) =>
        RunAsync(c => c.Load(heroId, ct), ct);

    public string? DefaultClipOverride(string heroId) => catalog?.DefaultClipOverride(heroId);

    public bool IsHidden(string heroId) => catalog?.IsHidden(heroId) ?? false;

    /// <summary>
    /// A hero's card image as PNG: from the cache when the game's copy has not changed, else decoded and cached.
    /// Null when the hero has none.
    /// </summary>
    public async Task<byte[]?> ReadPortraitAsync(HeroSummary hero, CancellationToken ct)
    {
        if (hero.CardImage is null)
        {
            return null;
        }

        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var source = panorama ?? throw new InvalidOperationException("The game is not open.");
                if (source.Checksum(hero.CardImage) is not { } checksum)
                {
                    logger.LogWarning("{Hero}: card image {Path} is not in the game files", hero.Id, hero.CardImage);
                    return null;
                }

                var key = ImageCache.Key(hero.Id, checksum, PortraitHeight);
                if (ImageCacheRead(key) is { } cached)
                {
                    return cached;
                }

                ct.ThrowIfCancellationRequested();
                var png = source.ReadPng(hero.CardImage, PortraitHeight);
                ImageCacheWrite(key, png);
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

    private async Task<T> RunAsync<T>(Func<HeroCatalog, T> work, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var c = catalog ?? throw new AssetFailureException(FailureKind.GameNotFound, "game", State.Problem ?? "The game is not open.");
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
