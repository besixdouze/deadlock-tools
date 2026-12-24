using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DeadlockTools.Core.Maps;

namespace DeadlockTools.App.Views;

/// <summary>
/// A map from above with the grid the exporter cuts maps into. Click a square to pick it, drag to pick several, or
/// move with the arrow keys and press Space. Starting on a picked square clears instead.
/// </summary>
public sealed class MapPicker : Control
{
    public static readonly StyledProperty<Bitmap?> PictureProperty = AvaloniaProperty.Register<MapPicker, Bitmap?>(nameof(Picture));

    public static readonly StyledProperty<MapOverview?> OverviewProperty = AvaloniaProperty.Register<MapPicker, MapOverview?>(nameof(Overview));

    public static readonly StyledProperty<IReadOnlySet<MapSquare>?> SquaresProperty =
        AvaloniaProperty.Register<MapPicker, IReadOnlySet<MapSquare>?>(nameof(Squares), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<IBrush?> GroundBrushProperty = AvaloniaProperty.Register<MapPicker, IBrush?>(nameof(GroundBrush));

    public static readonly StyledProperty<IBrush?> LineBrushProperty = AvaloniaProperty.Register<MapPicker, IBrush?>(nameof(LineBrush));

    public static readonly StyledProperty<IBrush?> PickedBrushProperty = AvaloniaProperty.Register<MapPicker, IBrush?>(nameof(PickedBrush));

    public static readonly StyledProperty<IBrush?> ShadeBrushProperty = AvaloniaProperty.Register<MapPicker, IBrush?>(nameof(ShadeBrush));

    private MapSquare? hovered;
    private MapSquare? focused;
    private MapSquare? last;
    private bool? painting;

    static MapPicker()
    {
        AffectsRender<MapPicker>(PictureProperty, OverviewProperty, SquaresProperty, GroundBrushProperty, LineBrushProperty, PickedBrushProperty, ShadeBrushProperty);
        FocusableProperty.OverrideDefaultValue<MapPicker>(true);
    }

    public Bitmap? Picture
    {
        get => GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    public MapOverview? Overview
    {
        get => GetValue(OverviewProperty);
        set => SetValue(OverviewProperty, value);
    }

    public IReadOnlySet<MapSquare>? Squares
    {
        get => GetValue(SquaresProperty);
        set => SetValue(SquaresProperty, value);
    }

    /// <summary>The streets' colour on the game's minimap, which is black with see-through buildings, meant to lie on a lit frame.</summary>
    public IBrush? GroundBrush
    {
        get => GetValue(GroundBrushProperty);
        set => SetValue(GroundBrushProperty, value);
    }

    public IBrush? LineBrush
    {
        get => GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    public IBrush? PickedBrush
    {
        get => GetValue(PickedBrushProperty);
        set => SetValue(PickedBrushProperty, value);
    }

    /// <summary>Laid over what is not picked, once something is.</summary>
    public IBrush? ShadeBrush
    {
        get => GetValue(ShadeBrushProperty);
        set => SetValue(ShadeBrushProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>Every square as a check box of its own, for screen readers and other programs that cannot see the picture.</summary>
    private sealed class Peer(MapPicker picker) : ControlAutomationPeer(picker)
    {
        private readonly Dictionary<MapSquare, SquarePeer> squares = [];

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override IReadOnlyList<AutomationPeer> GetOrCreateChildrenCore()
        {
            if (picker.Overview is not { } map)
            {
                return [];
            }

            var (first, end) = map.Squares;
            var children = new List<AutomationPeer>();
            for (var y = end.Y; y >= first.Y; y--)
            {
                for (var x = first.X; x <= end.X; x++)
                {
                    var square = new MapSquare(x, y);
                    if (!squares.TryGetValue(square, out var peer))
                    {
                        squares[square] = peer = new SquarePeer(this, picker, square);
                    }

                    children.Add(peer);
                }
            }

            return children;
        }

        /// <summary>The map or its picks changed.</summary>
        public void Changed(bool otherSquares)
        {
            if (otherSquares)
            {
                RaiseChildrenChangedEvent();
            }
            else
            {
                squares.Values.ToList().ForEach(static s => s.Changed());
            }
        }
    }

    private sealed class SquarePeer(Peer parent, MapPicker picker, MapSquare square) : UnrealizedElementAutomationPeer, IToggleProvider
    {
        private ToggleState told = ToggleState.Off;

        public ToggleState ToggleState => picker.Squares?.Contains(square) == true ? ToggleState.On : ToggleState.Off;

        public void Toggle() => picker.Set([square], ToggleState != ToggleState.On);

        public void Changed()
        {
            if (ToggleState != told)
            {
                var old = told;
                told = ToggleState;
                RaisePropertyChangedEvent(TogglePatternIdentifiers.ToggleStateProperty, old, told);
            }
        }

        protected override AutomationPeer GetParentCore() => parent;

        protected override string GetNameCore() => $"Square {square.X}, {square.Y}";

        protected override string GetClassNameCore() => nameof(MapSquare);

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.CheckBox;

        protected override string? GetAcceleratorKeyCore() => null;

        protected override string? GetAccessKeyCore() => null;

        protected override string? GetAutomationIdCore() => null;

        protected override AutomationPeer? GetLabeledByCore() => null;

        protected override bool IsContentElementCore() => true;

        protected override bool IsControlElementCore() => true;

        protected override bool IsOffscreenCore() => !picker.IsEffectivelyVisible;

        protected override Rect GetBoundingRectangleCore() =>
            picker.Overview is { } map && TopLevel.GetTopLevel(picker) is { } top && picker.TransformToVisual(top) is { } place
                ? picker.RectOf(square, map).TransformToAABB(place)
                : default;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var side = Math.Min(availableSize.Width, availableSize.Height);
        return double.IsFinite(side) ? new Size(side, side) : new Size(480, 480);
    }

    /// <summary>The square of this control the map fills: the ground it shows is square.</summary>
    private Rect Area
    {
        get
        {
            var side = Math.Min(Bounds.Width, Bounds.Height);
            return new Rect((Bounds.Width - side) / 2, (Bounds.Height - side) / 2, side, side);
        }
    }

    private Rect RectOf(MapSquare square, MapOverview map)
    {
        var area = Area;
        double X(double east) => area.X + (east - map.West) / (map.East - map.West) * area.Width;
        double Y(double north) => area.Y + (map.North - north) / (map.North - map.South) * area.Height;
        return new Rect(
            new Point(X(square.X * MapRules.SquareSize), Y((square.Y + 1) * MapRules.SquareSize)),
            new Point(X((square.X + 1) * MapRules.SquareSize), Y(square.Y * MapRules.SquareSize))).Intersect(area);
    }

    private MapSquare? At(Point point)
    {
        var area = Area;
        if (Overview is not { } map || area.Width <= 0 || !area.Contains(point))
        {
            return null;
        }

        var east = map.West + (point.X - area.X) / area.Width * (map.East - map.West);
        var north = map.North - (point.Y - area.Y) / area.Height * (map.North - map.South);
        return Inside(MapRules.SquareOf((float)east, (float)north), map);
    }

    private static MapSquare Inside(MapSquare square, MapOverview map)
    {
        var (first, end) = map.Squares;
        return new MapSquare(Math.Clamp(square.X, first.X, end.X), Math.Clamp(square.Y, first.Y, end.Y));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OverviewProperty)
        {
            hovered = focused = last = null;
            painting = null;
        }

        if (change.Property == OverviewProperty || change.Property == SquaresProperty)
        {
            (ControlAutomationPeer.FromElement(this) as Peer)?.Changed(otherSquares: change.Property == OverviewProperty);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && At(e.GetPosition(this)) is { } square)
        {
            painting = Squares?.Contains(square) != true;
            last = square;
            Set([square], painting.Value);
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var square = At(e.GetPosition(this));
        if (square != hovered)
        {
            hovered = square;
            InvalidateVisual();
        }

        if (painting is { } pick && square is { } now && now != last)
        {
            // A quick drag skips squares between two events: fill the line from the last one.
            var from = last ?? now;
            var steps = Math.Max(Math.Abs(now.X - from.X), Math.Abs(now.Y - from.Y));
            Set([.. Enumerable.Range(1, steps).Select(i => new MapSquare(
                from.X + (int)Math.Round((now.X - from.X) * (double)i / steps),
                from.Y + (int)Math.Round((now.Y - from.Y) * (double)i / steps)))], pick);
            last = now;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        painting = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        painting = null;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        hovered = null;
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Overview is not { } map || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        var (x, y) = e.Key switch
        {
            Key.Left => (-1, 0),
            Key.Right => (1, 0),
            Key.Up => (0, 1),
            Key.Down => (0, -1),
            _ => (0, 0),
        };
        if ((x, y) != (0, 0))
        {
            focused = focused is { } at ? Inside(new MapSquare(at.X + x, at.Y + y), map) : Inside(new MapSquare(0, 0), map);
            InvalidateVisual();
            e.Handled = true;
        }
        else if (e.Key == Key.Space && focused is { } square)
        {
            Set([square], Squares?.Contains(square) != true);
            e.Handled = true;
        }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        focused = null;
        InvalidateVisual();
    }

    private void Set(IReadOnlyList<MapSquare> changed, bool pick)
    {
        var next = Squares?.ToHashSet() ?? [];
        foreach (var square in changed)
        {
            _ = pick ? next.Add(square) : next.Remove(square);
        }

        SetCurrentValue(SquaresProperty, next);
    }

    public override void Render(DrawingContext context)
    {
        // Something to hit wherever the picture is see-through.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Overview is not { } map || Picture is not { } picture)
        {
            return;
        }

        var area = Area;
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            if (map.InColor)
            {
                context.DrawImage(picture, area);
            }
            else
            {
                using (context.PushOpacityMask(new ImageBrush(picture) { Stretch = Stretch.Fill }, area))
                {
                    context.FillRectangle(GroundBrush ?? Brushes.Gray, area);
                }
            }
        }

        var (first, end) = map.Squares;
        var picked = Squares is { Count: > 0 } some ? some : null;
        var edge = new Pen(PickedBrush, 2);
        for (var y = first.Y; y <= end.Y && picked is not null; y++)
        {
            for (var x = first.X; x <= end.X; x++)
            {
                if (!picked.Contains(new MapSquare(x, y)))
                {
                    context.FillRectangle(ShadeBrush ?? Brushes.Transparent, RectOf(new MapSquare(x, y), map));
                }
            }
        }

        if (map.InColor)
        {
            // A light line does not show on snow or concrete: it gets a faint dark edge.
            using (context.PushOpacity(0.4))
            {
                DrawGrid(context, new Pen(ShadeBrush, 3), map);
            }
        }

        DrawGrid(context, new Pen(LineBrush, 1), map);
        foreach (var square in picked ?? new HashSet<MapSquare>())
        {
            // Only the outline of a group: its inner edges would hide the map.
            var rect = RectOf(square, map);
            void Side(int dx, int dy, Point a, Point b)
            {
                if (!picked!.Contains(new MapSquare(square.X + dx, square.Y + dy)))
                {
                    context.DrawLine(edge, a, b);
                }
            }

            Side(0, 1, rect.TopLeft, rect.TopRight);
            Side(0, -1, rect.BottomLeft, rect.BottomRight);
            Side(-1, 0, rect.TopLeft, rect.BottomLeft);
            Side(1, 0, rect.TopRight, rect.BottomRight);
        }

        if ((focused ?? hovered) is { } current)
        {
            context.DrawRectangle(null, new Pen(PickedBrush, 1), RectOf(current, map).Deflate(2));
        }
    }

    private void DrawGrid(DrawingContext context, Pen pen, MapOverview map)
    {
        var (first, end) = map.Squares;
        for (var x = first.X; x < end.X; x++)
        {
            context.DrawLine(pen, RectOf(new MapSquare(x, end.Y), map).TopRight, RectOf(new MapSquare(x, first.Y), map).BottomRight);
        }

        for (var y = first.Y; y < end.Y; y++)
        {
            context.DrawLine(pen, RectOf(new MapSquare(first.X, y), map).TopLeft, RectOf(new MapSquare(end.X, y), map).TopRight);
        }

        context.DrawRectangle(pen, Area);
    }
}
