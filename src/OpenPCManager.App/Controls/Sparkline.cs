using System.Windows;
using System.Windows.Media;

namespace OpenPCManager.App.Controls;

/// <summary>The last minute of one reading, newest on the right. The current value is written above it.</summary>
public sealed class Sparkline : FrameworkElement
{
    public const int Capacity = 60;

    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The value at the top edge, or 0 to fit the highest reading.</summary>
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(Sparkline),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>When true, spaces the current samples across the full chart width instead of using <see cref="Capacity"/>.</summary>
    public static readonly DependencyProperty FitToCountProperty = DependencyProperty.Register(
        nameof(FitToCount), typeof(bool), typeof(Sparkline),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public bool FitToCount
    {
        get => (bool)GetValue(FitToCountProperty);
        set => SetValue(FitToCountProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth - 5, height = ActualHeight - 6;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var baselinePen = new Pen((Brush)FindResource("LineBrush"), 1);
        baselinePen.Freeze();
        dc.DrawLine(baselinePen, new Point(0, height + 5.5), new Point(ActualWidth, height + 5.5));
        if (Values is not { Count: > 0 } rawValues)
        {
            return;
        }

        var values = rawValues.Where(v => double.IsFinite(v) && v >= 0).ToList();
        if (values.Count == 0)
        {
            return;
        }

        var top = Maximum > 0 ? Maximum : Math.Max(values.Max(), 1);
        var intervals = FitToCount ? Math.Max(1, values.Count - 1) : Capacity - 1;
        Point At(int i) => new(
            width - (values.Count - 1 - i) * width / intervals,
            4 + height - Math.Clamp(values[i] / top, 0, 1) * height);

        var brand = ((SolidColorBrush)FindResource("CleanBrush")).Color;
        var dotBrush = new SolidColorBrush(brand);
        dotBrush.Freeze();
        if (values.Count > 1)
        {
            var line = new StreamGeometry();
            var area = new StreamGeometry();
            using (var l = line.Open())
            using (var a = area.Open())
            {
                l.BeginFigure(At(0), false, false);
                a.BeginFigure(new Point(At(0).X, height + 5), true, true);
                a.LineTo(At(0), false, false);
                for (var i = 1; i < values.Count; i++)
                {
                    l.LineTo(At(i), true, true);
                    a.LineTo(At(i), false, false);
                }

                a.LineTo(new Point(At(values.Count - 1).X, height + 5), false, false);
            }

            line.Freeze();
            area.Freeze();
            var areaBrush = new SolidColorBrush(Color.FromArgb(0x24, brand.R, brand.G, brand.B));
            areaBrush.Freeze();
            var strokePen = new Pen(dotBrush, 1.75) { LineJoin = PenLineJoin.Round };
            strokePen.Freeze();
            dc.DrawGeometry(areaBrush, null, area);
            dc.DrawGeometry(null, strokePen, line);
        }

        var dotPen = new Pen((Brush)FindResource("SurfaceBrush"), 1.5);
        dotPen.Freeze();
        dc.DrawEllipse(dotBrush, dotPen, At(values.Count - 1), 3.5, 3.5);
    }
}
