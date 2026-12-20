using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DeadlockTools.Viewport;

namespace DeadlockTools.App.Viewport;

/// <summary>
/// Shows a <see cref="HeroViewport"/> that renders off-screen: each frame is copied into a bitmap that Avalonia
/// draws like any other content, so menus, focus rings and overlays can sit on top of the hero.
/// </summary>
public sealed class OffscreenViewportControl : Control
{
    private readonly HeroViewport viewport;
    private WriteableBitmap? bitmap;
    private ViewportFrame? pending;
    private readonly Lock pendingLock = new();
    private Point? lastPointer;
    private PointerUpdateKind dragKind;

    public OffscreenViewportControl(HeroViewport viewport)
    {
        this.viewport = viewport;
        Focusable = true;
        ClipToBounds = true;
        viewport.FrameReady += OnFrameReady;
    }

    private void OnFrameReady(object? sender, ViewportFrame frame)
    {
        ViewportFrame? dropped;
        lock (pendingLock)
        {
            dropped = pending;
            pending = frame;
        }

        // A frame the interface had no time to show goes straight back.
        dropped?.Release();
        Dispatcher.UIThread.Post(ShowPending, DispatcherPriority.Render);
    }

    private void ShowPending()
    {
        ViewportFrame? frame;
        lock (pendingLock)
        {
            frame = pending;
            pending = null;
        }

        if (frame is null)
        {
            return;
        }

        try
        {
            var size = new PixelSize(frame.Width, frame.Height);
            if (bitmap is null || bitmap.PixelSize != size)
            {
                bitmap?.Dispose();
                var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
                bitmap = new WriteableBitmap(size, new Vector(96 * scaling, 96 * scaling), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }

            using var buffer = bitmap.Lock();
            CopyFlipped(frame, buffer);
        }
        finally
        {
            frame.Release();
        }

        InvalidateVisual();
    }

    private static unsafe void CopyFlipped(ViewportFrame frame, ILockedFramebuffer buffer)
    {
        // OpenGL rows run bottom-up; the bitmap's run top-down.
        var rowBytes = frame.Stride;
        fixed (byte* source = frame.Pixels)
        {
            for (var y = 0; y < frame.Height; y++)
            {
                var from = source + (long)(frame.Height - 1 - y) * rowBytes;
                var to = (byte*)buffer.Address + (long)y * buffer.RowBytes;
                Buffer.MemoryCopy(from, to, buffer.RowBytes, rowBytes);
            }
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        viewport.Resize((int)Math.Round(e.NewSize.Width * scaling), (int)Math.Round(e.NewSize.Height * scaling));
    }

    public override void Render(DrawingContext context)
    {
        if (bitmap is not null)
        {
            context.DrawImage(bitmap, new Rect(Bounds.Size));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        lastPointer = e.GetPosition(this);
        dragKind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (lastPointer is not { } last)
        {
            return;
        }

        var now = e.GetPosition(this);
        var delta = now - last;
        lastPointer = now;
        if (dragKind == PointerUpdateKind.LeftButtonPressed)
        {
            viewport.Orbit((float)delta.X, (float)delta.Y);
        }
        else
        {
            var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            viewport.Pan((float)(delta.X * scaling), (float)(delta.Y * scaling));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        lastPointer = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        viewport.Zoom((float)e.Delta.Y);
        e.Handled = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        viewport.FrameReady -= OnFrameReady;
        bitmap?.Dispose();
        bitmap = null;
    }
}
