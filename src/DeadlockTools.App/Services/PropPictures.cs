using System.Diagnostics;
using DeadlockTools.Core.Cache;
using DeadlockTools.Core.Props;
using DeadlockTools.Viewport;
using Microsoft.Extensions.Logging;

namespace DeadlockTools.App.Services;

/// <summary>
/// The pictures of the Props page. The game has none, so the app's own renderer draws each model once, off screen, and
/// the image cache keeps the result until a patch changes the model. The newest screenful goes first, from its top: those
/// are the cards on screen now, while older ones may have been scrolled past.
/// </summary>
public sealed class PropPictures(GameService game, ImageCache cache, ILoggerFactory loggers) : IDisposable
{
    /// <summary>Sharp on the largest card at 150% display scaling.</summary>
    public const int Pixels = 320;

    /// <summary>Raise this when the pictures themselves change, so older ones are drawn again.</summary>
    private const int Look = 1;

    /// <summary>A renderer keeps every model it has drawn; a new one starts empty.</summary>
    private const int PicturesPerRenderer = 120;

    private static readonly TimeSpan KeepRenderer = TimeSpan.FromSeconds(15);

    /// <summary>Cards that ask within this time of each other came on screen together.</summary>
    private static readonly TimeSpan SameScreenful = TimeSpan.FromMilliseconds(150);

    private readonly ILogger logger = loggers.CreateLogger("pictures");
    private readonly Lock gate = new();
    private readonly List<Request> waiting = [];
    private readonly SemaphoreSlim added = new(0);
    private Task? worker;
    private volatile bool disposed;
    private int screenful;
    private long lastAsked;

    private sealed record Request(PropSummary Prop, string Key, int Screenful, int Place, TaskCompletionSource<byte[]?> Done, CancellationToken Cancelled);

    /// <summary>A prop's picture as PNG with a clear background. Null when the model draws nothing by itself.</summary>
    /// <param name="place">Where the card is in the list: a screenful is drawn in this order.</param>
    public async Task<byte[]?> GetAsync(PropSummary prop, int place, CancellationToken ct)
    {
        var asked = AskedNow();
        var checksum = await game.ModelChecksumAsync(prop.ModelPath, ct).ConfigureAwait(false) ?? 0;
        var key = ImageCache.Key($"prop{Look}-{prop.Id}", checksum, Pixels);
        if (await Task.Run(() => Read(key), ct).ConfigureAwait(false) is { } cached)
        {
            return cached;
        }

        var request = new Request(prop, key, asked, place, new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously), ct);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            waiting.Add(request);
            worker ??= Task.Run(WorkAsync);
        }

        added.Release();
        return await request.Done.Task.WaitAsync(ct).ConfigureAwait(false);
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

    private async Task WorkAsync()
    {
        HeroViewport? renderer = null;
        var taken = 0;
        try
        {
            while (!disposed)
            {
                Request? request = null;
                lock (gate)
                {
                    waiting.RemoveAll(static r => r.Cancelled.IsCancellationRequested);
                    if (waiting.Count > 0)
                    {
                        request = waiting.MaxBy(static r => (r.Screenful, -r.Place))!;
                        waiting.Remove(request);
                    }
                    else if (renderer is null)
                    {
                        worker = null;
                        return;
                    }
                }

                if (request is null)
                {
                    // Nothing to draw: keep the renderer a moment, because starting one costs more than a page of pictures.
                    if (!await added.WaitAsync(KeepRenderer).ConfigureAwait(false))
                    {
                        renderer!.Dispose();
                        renderer = null;
                    }

                    continue;
                }

                try
                {
                    if (taken >= PicturesPerRenderer)
                    {
                        renderer?.Dispose();
                        renderer = null;
                    }

                    if (renderer is null)
                    {
                        var install = game.State.Install ?? throw new InvalidOperationException("The game is not open.");
                        renderer = new HeroViewport(install, ViewportPresentation.Offscreen, loggers.CreateLogger("vrf"));
                        taken = 0;
                        renderer.Start();
                        await renderer.Ready.ConfigureAwait(false);
                    }

                    taken++;
                    var pose = await game.PropPoseAsync(request.Prop, request.Cancelled).ConfigureAwait(false);
                    var png = await renderer.TakePictureAsync(request.Prop.ModelPath, pose, Pixels, request.Cancelled).ConfigureAwait(false);
                    if (png is not null)
                    {
                        Write(request.Key, png);
                    }

                    request.Done.TrySetResult(png);
                }
                catch (OperationCanceledException)
                {
                    request.Done.TrySetCanceled();
                }
                catch (Exception e)
                {
                    // One model that cannot be drawn must not stop the others.
                    logger.LogWarning(e, "No picture of {Prop}", request.Prop.Id);
                    request.Done.TrySetException(e);
                }
            }
        }
        finally
        {
            renderer?.Dispose();
        }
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

    private void Write(string key, byte[] png)
    {
        try
        {
            cache.Write(key, png);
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
        }

        added.Release();
        running?.Wait(TimeSpan.FromSeconds(5));
    }
}
