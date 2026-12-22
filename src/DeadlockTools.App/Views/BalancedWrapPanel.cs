using Avalonia;
using Avalonia.Controls;

namespace DeadlockTools.App.Views;

/// <summary>
/// A row of buttons that wraps into as few rows as the width allows, then evens the rows out: four buttons that do not
/// fit become two and two, never three and one alone (which is what a WrapPanel leaves). Children keep their order.
/// A child with the class "divider" is left out whenever the buttons take more than one row.
/// </summary>
public sealed class BalancedWrapPanel : Panel
{
    public const string DividerClass = "divider";

    public static readonly StyledProperty<double> ItemSpacingProperty = AvaloniaProperty.Register<BalancedWrapPanel, double>(nameof(ItemSpacing));

    public static readonly StyledProperty<double> LineSpacingProperty = AvaloniaProperty.Register<BalancedWrapPanel, double>(nameof(LineSpacing));

    static BalancedWrapPanel() => AffectsMeasure<BalancedWrapPanel>(ItemSpacingProperty, LineSpacingProperty);

    /// <summary>The space between two children in a row.</summary>
    public double ItemSpacing
    {
        get => GetValue(ItemSpacingProperty);
        set => SetValue(ItemSpacingProperty, value);
    }

    /// <summary>The space between two rows.</summary>
    public double LineSpacing
    {
        get => GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    /// <summary>
    /// Where each row starts for children of these widths: the fewest rows that fit <paramref name="available"/>, with the
    /// widest row as narrow as that number of rows allows. Returns the index of each row's first child.
    /// </summary>
    public static IReadOnlyList<int> RowStarts(IReadOnlyList<double> widths, double spacing, double available)
    {
        if (widths.Count == 0)
        {
            return [];
        }

        var greedy = Wrap(widths, spacing, available);
        if (greedy.Count == 1)
        {
            return greedy;
        }

        // Every row width that could come out of any split is a candidate limit; the smallest one that still gives the
        // same number of rows is the most even layout.
        var best = greedy;
        var bestWidth = WidestRow(widths, spacing, greedy);
        for (var first = 0; first < widths.Count; first++)
        {
            var run = 0.0;
            for (var last = first; last < widths.Count; last++)
            {
                run += widths[last] + (last > first ? spacing : 0);
                if (run >= bestWidth)
                {
                    break;
                }

                var rows = Wrap(widths, spacing, run);
                if (rows.Count == greedy.Count)
                {
                    var widest = WidestRow(widths, spacing, rows);
                    if (widest < bestWidth)
                    {
                        best = rows;
                        bestWidth = widest;
                    }
                }
            }
        }

        return best;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
        {
            child.Measure(Size.Infinity);
        }

        var (shown, rows) = Layout(availableSize.Width);
        return Extent(shown, rows);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (shown, rows) = Layout(finalSize.Width);
        foreach (var child in Children)
        {
            if (!shown.Contains(child))
            {
                // A divider that is left out: no room of its own.
                child.Arrange(default);
            }
        }

        var top = 0.0;
        for (var row = 0; row < rows.Count; row++)
        {
            var end = row + 1 < rows.Count ? rows[row + 1] : shown.Count;
            var height = 0.0;
            for (var i = rows[row]; i < end; i++)
            {
                height = Math.Max(height, shown[i].DesiredSize.Height);
            }

            var left = 0.0;
            for (var i = rows[row]; i < end; i++)
            {
                var size = shown[i].DesiredSize;
                shown[i].Arrange(new Rect(left, top, size.Width, height));
                left += size.Width + ItemSpacing;
            }

            top += height + LineSpacing;
        }

        return finalSize;
    }

    private static List<int> Wrap(IReadOnlyList<double> widths, double spacing, double available)
    {
        var starts = new List<int> { 0 };
        var run = 0.0;
        for (var i = 0; i < widths.Count; i++)
        {
            var next = run + widths[i] + (run > 0 ? spacing : 0);
            // Half a pixel of give: measured widths are rounded to the display's pixels.
            if (run > 0 && next > available + 0.5)
            {
                starts.Add(i);
                next = widths[i];
            }

            run = next;
        }

        return starts;
    }

    private static double WidestRow(IReadOnlyList<double> widths, double spacing, IReadOnlyList<int> starts)
    {
        var widest = 0.0;
        for (var row = 0; row < starts.Count; row++)
        {
            var end = row + 1 < starts.Count ? starts[row + 1] : widths.Count;
            var run = 0.0;
            for (var i = starts[row]; i < end; i++)
            {
                run += widths[i] + (i > starts[row] ? spacing : 0);
            }

            widest = Math.Max(widest, run);
        }

        return widest;
    }

    private (List<Control> Shown, IReadOnlyList<int> Rows) Layout(double available)
    {
        var all = Children.Where(static c => c.IsVisible).ToList();
        var rows = RowStarts([.. all.Select(static c => c.DesiredSize.Width)], ItemSpacing, available);
        if (rows.Count <= 1)
        {
            return (all, rows);
        }

        var buttons = all.Where(static c => !c.Classes.Contains(DividerClass)).ToList();
        return (buttons, RowStarts([.. buttons.Select(static c => c.DesiredSize.Width)], ItemSpacing, available));
    }

    private Size Extent(List<Control> shown, IReadOnlyList<int> rows)
    {
        var width = 0.0;
        var height = 0.0;
        for (var row = 0; row < rows.Count; row++)
        {
            var end = row + 1 < rows.Count ? rows[row + 1] : shown.Count;
            var run = 0.0;
            var tallest = 0.0;
            for (var i = rows[row]; i < end; i++)
            {
                run += shown[i].DesiredSize.Width + (i > rows[row] ? ItemSpacing : 0);
                tallest = Math.Max(tallest, shown[i].DesiredSize.Height);
            }

            width = Math.Max(width, run);
            height += tallest + (row > 0 ? LineSpacing : 0);
        }

        return new Size(width, height);
    }
}
