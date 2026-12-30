using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using DeadlockTools.Core.Cache;
using DeadlockTools.Core.Props;
using DeadlockTools.Viewport;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>How many props have their picture on disk.</summary>
public readonly record struct PicturesReady(int Ready, int Total)
{
    public bool All => Ready >= Total;
}

/// <summary>
/// The pictures of the Props page. The game has none, so the app's own renderer draws each model once, off screen, and
/// the image cache keeps the result until a patch changes the model. While the app has nothing better to do it draws
/// the ones still missing, so that the page is a page of images. A card on screen without one goes first: the newest
/// screenful, from its top, because older ones may have been scrolled past.
/// </summary>
/// <param name="busy">True while something that needs the computer more is going on, such as an export.</param>
public sealed class PropPictures(GameService game, ImageCache cache, Func<bool> busy, ILoggerFactory loggers) : IDisposable
{
    /// <summary>Sharp on the largest card at 150% display scaling.</summary>
    public const int Pixels = 320;

    private const string KeyPrefix = "prop";

    /// <summary>Raise this when the pictures themselves change, so older ones are drawn again.</summary>
    private const int Look = 2;

    /// <summary>
    /// A renderer keeps every model it has drawn; a new one starts empty. It also has to prepare its shaders again, up
    /// to seconds each the first time on a computer, so it is not replaced more often than the memory asks for.
    /// </summary>
    private const int PicturesPerRenderer = 600;

    /// <summary>The cache is left this much room for the other pictures of the app.</summary>
    private const long RoomToLeave = 4L << 20;

    private static readonly TimeSpan KeepRenderer = TimeSpan.FromSeconds(15);

    /// <summary>Cards that ask within this time of each other came on screen together.</summary>
    private static readonly TimeSpan SameScreenful = TimeSpan.FromMilliseconds(150);

    /// <summary>A card gone within this time has nothing drawn for it: dragging the scroll bar shows hundreds a second.</summary>
    private static readonly TimeSpan ScrolledPast = TimeSpan.FromMilliseconds(120);

    /// <summary>Nothing is drawn ahead until the page has been still for this long.</summary>
    private static readonly TimeSpan Still = TimeSpan.FromMilliseconds(800);

    private static readonly TimeSpan LookAgain = TimeSpan.FromSeconds(3);

    private readonly ILogger logger = loggers.CreateLogger("pictures");
    private readonly Lock gate = new();
    private readonly List<Request> waiting = [];
    private readonly Queue<(PropSummary Prop, string Key)> ahead = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly SemaphoreSlim reading = new(4);
    private Dictionary<string, string> keys = [];
    private Task? worker;
    private volatile bool disposed;
    private int holds;
    private int screenful;
    private long lastAsked;
    private long lastReported;
    private PicturesReady ready;

    private sealed record Request(PropSummary Prop, string Key, int Screenful, int Place, TaskCompletionSource<byte[]?> Done, CancellationToken Cancelled);

    /// <summary>Raised a few times a second at most, on a thread of its own, while pictures are drawn ahead.</summary>
    public event EventHandler<PicturesReady>? Progressed;

    /// <summary>A prop's picture (WebP) with a clear background. Null when the model draws nothing by itself.</summary>
    /// <param name="place">Where the card is in the list: a screenful is drawn in this order.</param>
    public async Task<byte[]?> GetAsync(PropSummary prop, int place, CancellationToken ct)
    {
        AskedNow();
        string? key;
        lock (gate)
        {
            key = keys.GetValueOrDefault(prop.Id);
        }

        key ??= KeyOf(prop, await game.ModelChecksumAsync(prop.ModelPath, ct).ConfigureAwait(false));
        await reading.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await Task.Run(() => Read(key), ct).ConfigureAwait(false) is { } cached)
            {
                return cached.Length > 0 ? cached : null;
            }
        }
        finally
        {
            reading.Release();
        }

        await Task.Delay(ScrolledPast, ct).ConfigureAwait(false);
        var request = new Request(prop, key, AskedNow(), place, new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously), ct);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            waiting.Add(request);
            StartWorker();
        }

        return await request.Done.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Draws the pictures that are missing, in the order of the list, slowly and only while nothing else needs the
    /// computer. Pictures of models that are gone or changed are deleted.
    /// </summary>
    public async Task PrepareAsync(IReadOnlyList<PropSummary> props)
    {
        var checksums = await game.ModelChecksumsAsync([.. props.Select(static p => p.ModelPath)], CancellationToken.None).ConfigureAwait(false);
        await Task.Run(() =>
        {
            var wanted = props.Zip(checksums).Select(static p => (Prop: p.First, Key: KeyOf(p.First, p.Second))).ToList();
            var names = wanted.Select(static w => w.Key).ToHashSet(StringComparer.Ordinal);
            var there = cache.Keys(KeyPrefix);
            var stale = there.Where(k => !names.Contains(k)).ToList();
            stale.ForEach(cache.Remove);

            var missing = wanted.Where(w => !there.Contains(w.Key)).ToList();
            logger.LogInformation("Pictures of props: {Ready} ready, {Missing} to draw, {Stale} old ones deleted", wanted.Count - missing.Count, missing.Count, stale.Count);
            lock (gate)
            {
                keys = wanted.ToDictionary(static w => w.Prop.Id, static w => w.Key);
                ready = new PicturesReady(wanted.Count - missing.Count, wanted.Count);
                ahead.Clear();
                missing.ForEach(ahead.Enqueue);
                if (!disposed && missing.Count > 0)
                {
                    StartWorker();
                }
            }

            Report(now: true);
        }).ConfigureAwait(false);
    }

    /// <summary>Stops drawing ahead. Cards on screen still get theirs.</summary>
    public void StopPreparing()
    {
        lock (gate)
        {
            ahead.Clear();
            ready = default;
        }

        Report(now: true);
    }

    /// <summary>Nothing is drawn ahead until the result is disposed: a 3D preview is open.</summary>
    public IDisposable Hold()
    {
        Interlocked.Increment(ref holds);
        return new Released(this);
    }

    private sealed class Released(PropPictures owner) : IDisposable
    {
        private int done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) == 0)
            {
                Interlocked.Decrement(ref owner.holds);
            }
        }
    }

    /// <summary>Other rules can find other parts in the same model, so those are in the name too.</summary>
    private static string KeyOf(PropSummary prop, uint? checksum) => ImageCache.Key($"{KeyPrefix}{Look}-{prop.Id}{(prop.CutOut is { } cut ? $"-{PartsMark(cut)}" : "")}", checksum ?? 0, Pixels) + ".webp";

    private static string PartsMark(CutOut cut) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(',', cut.Parts))))[..8];

    /// <summary>Call with the gate held.</summary>
    private void StartWorker()
    {
        worker ??= Task.Run(WorkAsync);
        if (wake.CurrentCount == 0)
        {
            wake.Release();
        }
    }

    /// <summary>The number of the screenful a request made now belongs to.</summary>
    private int AskedNow()
    {
        lock (gate)
        {
            var now = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(lastAsked, now) > SameScreenful)
            {
                screenful++;
            }

            lastAsked = now;
            return screenful;
        }
    }

    private Request? NextOnScreen()
    {
        lock (gate)
        {
            waiting.RemoveAll(static r => r.Cancelled.IsCancellationRequested);
            var next = waiting.MaxBy(static r => (r.Screenful, -r.Place));
            if (next is not null)
            {
                waiting.Remove(next);
            }

            return next;
        }
    }

    private Request? NextAhead()
    {
        lock (gate)
        {
            // Cards on screen may have had some of these drawn in the meantime.
            while (ahead.TryDequeue(out var next))
            {
                if (cache.Room < RoomToLeave)
                {
                    logger.LogInformation("The picture cache is full; {Count} pictures of props are drawn when their card comes on screen", ahead.Count + 1);
                    ahead.Clear();
                    return null;
                }

                if (!cache.Contains(next.Key))
                {
                    return new Request(next.Prop, next.Key, 0, 0, new TaskCompletionSource<byte[]?>(), CancellationToken.None);
                }
            }

            return null;
        }
    }

    private bool HasAhead()
    {
        lock (gate)
        {
            return ahead.Count > 0;
        }
    }

    private async Task WorkAsync()
    {
        HeroViewport? renderer = null;
        var taken = 0;
        void Close()
        {
            renderer?.Dispose();
            renderer = null;
        }

        try
        {
            while (!disposed)
            {
                var request = NextOnScreen();
                var onScreen = request is not null;
                if (request is null && HasAhead())
                {
                    if (Volatile.Read(ref holds) > 0 || busy())
                    {
                        Close();
                        await wake.WaitAsync(LookAgain).ConfigureAwait(false);
                        continue;
                    }

                    var still = Stopwatch.GetElapsedTime(Volatile.Read(ref lastAsked));
                    if (still < Still)
                    {
                        await wake.WaitAsync(Still - still).ConfigureAwait(false);
                        continue;
                    }

                    request = NextAhead();
                }

                if (request is null)
                {
                    // Nothing to draw: keep the renderer a moment, because starting one costs more than a page of pictures.
                    if (renderer is not null)
                    {
                        if (!await wake.WaitAsync(KeepRenderer).ConfigureAwait(false))
                        {
                            Close();
                        }

                        continue;
                    }

                    lock (gate)
                    {
                        if (waiting.Count == 0 && ahead.Count == 0)
                        {
                            worker = null;
                            return;
                        }
                    }

                    continue;
                }

                var started = Stopwatch.GetTimestamp();
                try
                {
                    if (taken >= PicturesPerRenderer)
                    {
                        Close();
                    }

                    if (renderer is null)
                    {
                        var install = game.State.Install ?? throw new InvalidOperationException("The game is not open.");
                        renderer = HeroViewport.ForPictures(install, loggers.CreateLogger("vrf"));
                        taken = 0;
                        renderer.Start();
                        await renderer.Ready.ConfigureAwait(false);
                    }

                    taken++;
                    var pose = await game.PropPoseAsync(request.Prop, request.Cancelled).ConfigureAwait(false);
                    var posed = Stopwatch.GetElapsedTime(started);
                    var picture = await renderer.TakePictureAsync(request.Prop.ModelPath, pose, Pixels, request.Cancelled, request.Prop.CutOut?.Parts).ConfigureAwait(false);
                    // An empty file says that there is nothing to see, so it is not drawn again.
                    var drawn = Stopwatch.GetElapsedTime(started);
                    Write(request.Key, picture ?? []);
                    logger.LogDebug("{Prop}: pose {Pose:0} ms, picture {Draw:0} ms, saved in {Save:0} ms", request.Prop.Id, posed.TotalMilliseconds, (drawn - posed).TotalMilliseconds, (Stopwatch.GetElapsedTime(started) - drawn).TotalMilliseconds);
                    Drawn();
                    request.Done.TrySetResult(picture);
                }
                catch (OperationCanceledException)
                {
                    request.Done.TrySetCanceled();
                }
                catch (Exception e)
                {
                    // One model that cannot be drawn must not stop the others.
                    logger.LogWarning(e, "No picture of {Prop}", request.Prop.Id);
                    if (onScreen)
                    {
                        request.Done.TrySetException(e);
                    }
                }

                if (!onScreen)
                {
                    // As long a rest as the picture took: half of one processor core, and a graphics card that is mostly free.
                    var took = Stopwatch.GetElapsedTime(started);
                    await wake.WaitAsync(took < TimeSpan.FromSeconds(1) ? took : TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            Close();
        }
    }

    private void Drawn()
    {
        lock (gate)
        {
            if (ready.Total > 0)
            {
                ready = ready with { Ready = Math.Min(ready.Ready + 1, ready.Total) };
            }
        }

        Report(now: false);
    }

    private void Report(bool now)
    {
        PicturesReady state;
        lock (gate)
        {
            if (!now && !ready.All && Stopwatch.GetElapsedTime(lastReported) < TimeSpan.FromMilliseconds(500))
            {
                return;
            }

            lastReported = Stopwatch.GetTimestamp();
            state = ready;
        }

        Progressed?.Invoke(this, state);
    }

    private byte[]? Read(string key)
    {
        try
        {
            return cache.TryRead(key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "Image cache read failed for {Key}", key);
            return null;
        }
    }

    private void Write(string key, byte[] picture)
    {
        try
        {
            cache.Write(key, picture);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The picture still shows; it is drawn again next time.
            logger.LogWarning(e, "Image cache write failed for {Key}", key);
        }
    }

    public void Dispose()
    {
        Task? running;
        lock (gate)
        {
            disposed = true;
            running = worker;
            foreach (var request in waiting)
            {
                request.Done.TrySetCanceled();
            }

            waiting.Clear();
            ahead.Clear();
            if (wake.CurrentCount == 0)
            {
                wake.Release();
            }
        }

        running?.Wait(TimeSpan.FromSeconds(5));
    }
}
