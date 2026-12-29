using System.Windows;
using System.Windows.Media;

namespace OpenPCManager.App.Controls;

/// <summary>
/// The health score as the height of the sun: 0 is the horizon, 100 is noon. At night it is the moon.
/// The number is always written out next to it.
/// </summary>
public sealed class SunPath : FrameworkElement
{
    public static readonly DependencyProperty ScoreProperty = DependencyProperty.Register(
        nameof(Score), typeof(int), typeof(SunPath),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    // How far the sun has risen towards its score; only the entrance animation moves it below 1.
    private static readonly DependencyProperty RiseProperty = DependencyProperty.Register(
        "Rise", typeof(double), typeof(SunPath),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Color DaySun = Color.FromRgb(0xFF, 0xD9, 0xA3);
    private static readonly Color Moon = Color.FromRgb(0xE4, 0xEE, 0xFB);

    public SunPath()
    {
        IsHitTestVisible = false;
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue)
            {
                Motion.Play(this, RiseProperty, 0, 1, Motion.Sky);
            }
        };
    }

    public int Score
    {
        get => (int)GetValue(ScoreProperty);
        set => SetValue(ScoreProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        const double glow = 44;
        var radiusX = ActualWidth / 2 - 14;
        var radiusY = ActualHeight - 26;
        if (radiusX <= 0 || radiusY <= 0)
        {
            return;
        }

        var centre = new Point(ActualWidth / 2, ActualHeight - 2);
        Point At(double score)
        {
            var angle = Math.PI - score / 100 * Math.PI / 2;
            return new Point(centre.X + radiusX * Math.Cos(angle), centre.Y - radiusY * Math.Sin(angle));
        }

        var score = Math.Clamp(Score, 0, 100) * (double)GetValue(RiseProperty);
        var sun = At(score);

        // A soft shadow inside the arc, so the score written there stays readable over any landscape.
        var tint = SkyScene.Tint;
        var shadow = new RadialGradientBrush(
        [
            new GradientStop(Color.FromArgb(0xB4, tint.R, tint.G, tint.B), 0),
            new GradientStop(Color.FromArgb(0x80, tint.R, tint.G, tint.B), 0.4),
            new GradientStop(Color.FromArgb(0x24, tint.R, tint.G, tint.B), 0.76),
            new GradientStop(Color.FromArgb(0, tint.R, tint.G, tint.B), 1),
        ]);
        shadow.Freeze();
        dc.DrawEllipse(shadow, null, new Point(centre.X, centre.Y - radiusY * 0.22), radiusX * 1.15, radiusY * 1.05);

        // The whole day, then the part already climbed.
        dc.DrawGeometry(null, Stroke(0x4D, 1.5), Arc(At(0), At(200), radiusX, radiusY));
        if (score > 0.5)
        {
            dc.DrawGeometry(null, Stroke(0xE6, 2.5), Arc(At(0), sun, radiusX, radiusY));
        }

        var markBrush = new SolidColorBrush(Ink(0xB0));
        markBrush.Freeze();
        for (var mark = 0; mark <= 100; mark += 25)
        {
            dc.DrawEllipse(markBrush, null, At(mark), 2, 2);
        }

        var colour = Palette.IsDark ? Moon : DaySun;
        var halo = new RadialGradientBrush(
        [
            new GradientStop(Color.FromArgb(0xB4, colour.R, colour.G, colour.B), 0),
            new GradientStop(Color.FromArgb(0x3C, colour.R, colour.G, colour.B), 0.45),
            new GradientStop(Color.FromArgb(0, colour.R, colour.G, colour.B), 1),
        ]);
        halo.Freeze();
        var sunBrush = new SolidColorBrush(colour);
        sunBrush.Freeze();
        var rim = new SolidColorBrush(Ink(0xFF));
        rim.Freeze();
        var sunPen = new Pen(rim, 1.5);
        sunPen.Freeze();
        dc.DrawEllipse(halo, null, sun, glow, glow);
        dc.DrawEllipse(sunBrush, sunPen, sun, 11, 11);
    }

    private static Color Ink(byte alpha)
    {
        var ink = Palette.Get("OnArt", Palette.IsDark);
        return Color.FromArgb(alpha, ink.R, ink.G, ink.B);
    }

    private static Pen Stroke(byte alpha, double thickness)
    {
        var brush = new SolidColorBrush(Ink(alpha));
        brush.Freeze();
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        pen.Freeze();
        return pen;
    }

    private static StreamGeometry Arc(Point from, Point to, double radiusX, double radiusY)
    {
        var arc = new StreamGeometry();
        using (var context = arc.Open())
        {
            context.BeginFigure(from, false, false);
            context.ArcTo(to, new Size(radiusX, radiusY), 0, false, SweepDirection.Clockwise, true, false);
        }

        arc.Freeze();
        return arc;
    }
}
