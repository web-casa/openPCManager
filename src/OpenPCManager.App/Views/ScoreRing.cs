using System.Windows;
using System.Windows.Media;

namespace OpenPCManager.App.Views;

public sealed class ScoreRing : FrameworkElement
{
    public static readonly DependencyProperty ScoreProperty = DependencyProperty.Register(
        nameof(Score), typeof(int), typeof(ScoreRing),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    // How much of the arc is drawn; only the entrance animation moves it below 1.
    private static readonly DependencyProperty SweepProperty = DependencyProperty.Register(
        "Sweep", typeof(double), typeof(ScoreRing),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public ScoreRing() => IsVisibleChanged += (_, e) =>
    {
        if (Motion.Enabled && (bool)e.NewValue)
        {
            BeginAnimation(SweepProperty, Motion.Tween(0, 1, 800));
        }
    };

    public int Score
    {
        get => (int)GetValue(ScoreProperty);
        set => SetValue(ScoreProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        const double thickness = 13;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var radius = (Math.Min(ActualWidth, ActualHeight) - thickness) / 2;
        var brand = (Brush)FindResource("BrandBrush");

        dc.DrawEllipse(null, new Pen((Brush)FindResource("FreeBrush"), thickness), center, radius, radius);

        var angle = Math.Min(Score * (double)GetValue(SweepProperty), 99.99) / 100 * 2 * Math.PI;
        if (angle <= 0)
        {
            return;
        }

        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var arc = new StreamGeometry();
        using (var context = arc.Open())
        {
            context.BeginFigure(start, false, false);
            context.ArcTo(end, new Size(radius, radius), 0, angle > Math.PI, SweepDirection.Clockwise, true, false);
        }

        dc.DrawGeometry(null, new Pen(brand, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
    }
}
