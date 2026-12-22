using Avalonia;
using Avalonia.Controls;

namespace DeadlockTools.App.Views;

/// <summary>
/// Lays its children out in columns of equal width. Each row is as tall as its tallest child (a UniformGrid would make
/// every row as tall as the tallest of all). Styles set the number of columns from the page's width.
/// </summary>
public sealed class ColumnsPanel : Panel
{
    public static readonly StyledProperty<int> ColumnsProperty =
        AvaloniaProperty.Register<ColumnsPanel, int>(nameof(Columns), 1, validate: static value => value >= 1);

    public static readonly StyledProperty<double> SpacingProperty = AvaloniaProperty.Register<ColumnsPanel, double>(nameof(Spacing));

    static ColumnsPanel() => AffectsMeasure<ColumnsPanel>(ColumnsProperty, SpacingProperty);

    public int Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    /// <summary>The space between columns and between rows.</summary>
    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = ColumnWidth(availableSize.Width);
        var widest = 0.0;
        foreach (var child in Children)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            widest = Math.Max(widest, child.DesiredSize.Width);
        }

        var rows = RowHeights();
        var height = rows.Sum() + (Spacing * Math.Max(0, rows.Count - 1));
        return new Size(double.IsInfinity(width) ? (widest * Columns) + (Spacing * (Columns - 1)) : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = ColumnWidth(finalSize.Width);
        var rows = RowHeights();
        var shown = Children.Where(static c => c.IsVisible).ToList();
        var top = 0.0;
        for (var i = 0; i < shown.Count; i++)
        {
            var column = i % Columns;
            if (column == 0 && i > 0)
            {
                top += rows[(i / Columns) - 1] + Spacing;
            }

            shown[i].Arrange(new Rect(column * (width + Spacing), top, width, rows[i / Columns]));
        }

        return finalSize;
    }

    private double ColumnWidth(double width) => Math.Max(0, (width - (Spacing * (Columns - 1))) / Columns);

    private List<double> RowHeights() =>
        [.. Children.Where(static c => c.IsVisible).Chunk(Columns).Select(static row => row.Max(static c => c.DesiredSize.Height))];
}
