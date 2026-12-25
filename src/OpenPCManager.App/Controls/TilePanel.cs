using System.Windows;
using System.Windows.Controls;

namespace OpenPCManager.App.Controls;

/// <summary>
/// Equal tiles in as many columns as fit. A last row that is not full stretches to the edge,
/// so the block is always a clean rectangle at any window width.
/// </summary>
public sealed class TilePanel : Panel
{
    public static readonly DependencyProperty MinTileWidthProperty = DependencyProperty.Register(
        nameof(MinTileWidth), typeof(double), typeof(TilePanel),
        new FrameworkPropertyMetadata(220.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(TilePanel),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MinTileWidth
    {
        get => (double)GetValue(MinTileWidthProperty);
        set => SetValue(MinTileWidthProperty, value);
    }

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? MinTileWidth * 3 : available.Width;
        var height = 0.0;
        foreach (var (row, tileWidth) in Rows(width))
        {
            foreach (var child in row)
            {
                child.Measure(new Size(tileWidth, double.PositiveInfinity));
            }

            height += row.Max(c => c.DesiredSize.Height) + (height > 0 ? Gap : 0);
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var y = 0.0;
        foreach (var (row, tileWidth) in Rows(final.Width))
        {
            var height = row.Max(c => c.DesiredSize.Height);
            for (var i = 0; i < row.Length; i++)
            {
                row[i].Arrange(new Rect(i * (tileWidth + Gap), y, tileWidth, height));
            }

            y += height + Gap;
        }

        return final;
    }

    private IEnumerable<(UIElement[] Row, double TileWidth)> Rows(double width)
    {
        var children = InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToArray();
        var columns = ColumnsFor(width, MinTileWidth, Gap, children.Length);
        return children.Chunk(columns).Select(row => (row, Math.Max(0, (width - Gap * (row.Length - 1)) / row.Length)));
    }

    /// <summary>As many columns as fit, avoiding a last row with a single stretched tile where possible.</summary>
    public static int ColumnsFor(double width, double minimum, double gap, int count)
    {
        var fit = Math.Clamp((int)((width + gap) / (minimum + gap)), 1, Math.Max(1, count));
        return fit > 2 && count % fit == 1 ? fit - 1 : fit;
    }
}
