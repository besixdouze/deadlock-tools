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
    /// <summary>Let go on detach: a control something still holds must not keep a hero's renderer alive.</summary>
    private HeroViewport? viewport;
    private WriteableBitmap? bitmap;
    private bool bitmapTransparent;
    private ViewportFrame? pending;
    private readonly Lock pendingLock = new();
    private Point? lastPointer;
    private PointerUpdateKind dragKind;

    /// <summary>Frames carry alpha (the viewport renders with <c>ViewportOptions.Transparent</c>): blend them over the page.</summary>
    public bool Transparent { get; set; }

    public OffscreenViewportControl(HeroViewport viewport)
    {
        this.viewport = viewport;
        Focusable = true;
        ClipToBounds = true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (viewport is not null)
        {
            viewport.FrameReady += OnFrameReady;
        }
    }

    /// <summary>The camera from the keyboard: arrows orbit, Shift+arrows pan, plus and minus zoom.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        const float step = 24;
        var pan = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        (float x, float y)? move = e.Key switch
        {
            Key.Left => (-step, 0),
            Key.Right => (step, 0),
            Key.Up => (0, -step),
            Key.Down => (0, step),
            _ => null,
        };
        if (move is { } m)
        {
            if (pan)
            {
                viewport?.Pan(m.x, m.y);
            }
            else
            {
                viewport?.Orbit(m.x, m.y);
            }

            e.Handled = true;
        }
        else if (e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract)
        {
            viewport?.Zoom(e.Key is Key.OemPlus or Key.Add ? 1 : -1);
            e.Handled = true;
        }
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
            if (bitmap is null || bitmap.PixelSize != size || bitmapTransparent != Transparent)
            {
                bitmap?.Dispose();
                // Transparent frames come cleared to zero, so their colours are already multiplied by coverage.
                // 96 DPI keeps the bitmap's size equal to its pixel size: drawn with a source rectangle in scaled units,
                // a 144 DPI bitmap showed only its top-left two thirds at 150% display scaling.
                bitmapTransparent = Transparent;
                bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888,
                    Transparent ? AlphaFormat.Premul : AlphaFormat.Opaque);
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
        viewport?.Resize((int)Math.Round(e.NewSize.Width * scaling), (int)Math.Round(e.NewSize.Height * scaling));
    }

    public override void Render(DrawingContext context)
    {
        if (bitmap is not null)
        {
            // The whole frame, by pixels, into the control: the frame has the control's size times the display scaling.
            context.DrawImage(bitmap, new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height), new Rect(Bounds.Size));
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
            viewport?.Orbit((float)delta.X, (float)delta.Y);
        }
        else
        {
            var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            viewport?.Pan((float)(delta.X * scaling), (float)(delta.Y * scaling));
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
        viewport?.Zoom((float)e.Delta.Y);
        e.Handled = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (viewport is not null)
        {
            viewport.FrameReady -= OnFrameReady;
            viewport = null;
        }

        lock (pendingLock)
        {
            pending?.Release();
            pending = null;
        }

        bitmap?.Dispose();
        bitmap = null;
    }
}
