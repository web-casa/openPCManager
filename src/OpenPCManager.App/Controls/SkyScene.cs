using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenPCManager.Core;

namespace OpenPCManager.App.Controls;

/// <summary>
/// The landscape whose weather is the state of the PC. Day in the light theme, night in the dark one.
/// All six pictures share one composition, so a change of weather is a cross-fade.
/// </summary>
public sealed class SkyScene : Grid
{
    // The pictures are drawn a little larger than the scene, which leaves room to follow the pointer.
    private const double Overscan = 12;

    private static readonly Dictionary<string, BitmapImage> Cache = [];

    public static readonly DependencyProperty WeatherProperty = DependencyProperty.Register(
        nameof(Weather), typeof(Weather), typeof(SkyScene),
        new PropertyMetadata(Weather.Clear, (d, _) => ((SkyScene)d).ShowWeather()));

    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(CornerRadius), typeof(SkyScene), new PropertyMetadata(default(CornerRadius)));

    /// <summary>Darkens the left side, where the text is, so white text keeps a contrast of 4.5:1.</summary>
    public static readonly DependencyProperty ShadeProperty = DependencyProperty.Register(
        nameof(Shade), typeof(double), typeof(SkyScene),
        new PropertyMetadata(0.0, (d, e) => ((SkyScene)d)._shade.Opacity = (double)e.NewValue));

    /// <summary>Darkens a band along the top, for navigation that runs the full width.</summary>
    public static readonly DependencyProperty VeilProperty = DependencyProperty.Register(
        nameof(Veil), typeof(double), typeof(SkyScene),
        new PropertyMetadata(0.0, (d, e) => ((SkyScene)d)._veil.Opacity = (double)e.NewValue));

    private readonly TranslateTransform _shift = new();
    private readonly Image _back = Picture();
    private readonly Image _front = Picture();
    private readonly Border _shade = new() { Opacity = 0, IsHitTestVisible = false };
    private readonly Border _veil = new() { Opacity = 0, IsHitTestVisible = false };
    private Point _target;
    private Window? _window;
    private bool _moving;

    public SkyScene()
    {
        IsHitTestVisible = false;
        var pictures = new Grid { Margin = new Thickness(-Overscan), RenderTransform = _shift };
        pictures.Children.Add(_back);
        pictures.Children.Add(_front);
        Children.Add(pictures);
        Children.Add(_shade);
        Children.Add(_veil);
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    public Weather Weather
    {
        get => (Weather)GetValue(WeatherProperty);
        set => SetValue(WeatherProperty, value);
    }

    public CornerRadius Radius
    {
        get => (CornerRadius)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    public double Shade
    {
        get => (double)GetValue(ShadeProperty);
        set => SetValue(ShadeProperty, value);
    }

    public double Veil
    {
        get => (double)GetValue(VeilProperty);
        set => SetValue(VeilProperty, value);
    }

    /// <summary>What darkens the picture behind text: deep blue by day, near black at night.</summary>
    public static Color Tint => Palette.IsDark ? Color.FromRgb(0x08, 0x12, 0x20) : Color.FromRgb(0x06, 0x40, 0xA6);

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        var tint = Tint;
        var shadeBrush = new LinearGradientBrush(
        [
            new GradientStop(Color.FromArgb(0xD8, tint.R, tint.G, tint.B), 0),
            new GradientStop(Color.FromArgb(0xC0, tint.R, tint.G, tint.B), 0.5),
            new GradientStop(Color.FromArgb(0, tint.R, tint.G, tint.B), 1),
        ], new Point(0, 0), new Point(0.85, 0.35));
        shadeBrush.Freeze();
        _shade.Background = shadeBrush;
        var veilBrush = new LinearGradientBrush(
        [
            new GradientStop(Color.FromArgb(0xFF, tint.R, tint.G, tint.B), 0),
            new GradientStop(Color.FromArgb(0xE6, tint.R, tint.G, tint.B), 0.34),
            new GradientStop(Color.FromArgb(0, tint.R, tint.G, tint.B), 0.72),
        ], new Point(0, 0), new Point(0, 1));
        veilBrush.Freeze();
        _veil.Background = veilBrush;
        ShowWeather();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        Clip = Outline(RenderSize, Radius);
    }

    private static Geometry Outline(Size size, CornerRadius r)
    {
        var shape = new StreamGeometry();
        using (var c = shape.Open())
        {
            c.BeginFigure(new Point(r.TopLeft, 0), true, true);
            c.LineTo(new Point(size.Width - r.TopRight, 0), false, false);
            Corner(c, new Point(size.Width, r.TopRight), r.TopRight);
            c.LineTo(new Point(size.Width, size.Height - r.BottomRight), false, false);
            Corner(c, new Point(size.Width - r.BottomRight, size.Height), r.BottomRight);
            c.LineTo(new Point(r.BottomLeft, size.Height), false, false);
            Corner(c, new Point(0, size.Height - r.BottomLeft), r.BottomLeft);
            c.LineTo(new Point(0, r.TopLeft), false, false);
            Corner(c, new Point(r.TopLeft, 0), r.TopLeft);
        }

        shape.Freeze();
        return shape;

        static void Corner(StreamGeometryContext c, Point to, double radius) =>
            c.ArcTo(to, new Size(radius, radius), 90, false, SweepDirection.Clockwise, false, false);
    }

    private void ShowWeather()
    {
        if (!IsInitialized)
        {
            return;
        }

        var next = Load(Weather, Palette.IsDark);
        if (ReferenceEquals(_front.Source, next))
        {
            return;
        }

        _back.Source = _front.Source;
        _front.Source = next;
        if (_back.Source is not null)
        {
            Motion.Play(_front, OpacityProperty, 0, 1, Motion.Sky);
        }
    }

    private static BitmapImage Load(Weather weather, bool dark)
    {
        var name = $"{weather.ToString().ToLowerInvariant()}-{(dark ? "night" : "day")}";
        if (!Cache.TryGetValue(name, out var image))
        {
            image = new BitmapImage(new Uri($"pack://application:,,,/openPCManager;component/Assets/Sky/{name}.jpg"));
            image.Freeze();
            Cache[name] = image;
        }

        return image;
    }

    private static Image Picture() => new()
    {
        Stretch = Stretch.UniformToFill,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
    };

    private void Attach()
    {
        Detach();
        if (Motion.Enabled && Window.GetWindow(this) is { } window)
        {
            _window = window;
            _window.PreviewMouseMove += Follow;
        }
    }

    private void Detach()
    {
        if (_window is not null)
        {
            _window.PreviewMouseMove -= Follow;
            _window = null;
        }

        StopMoving();
    }

    private void Follow(object sender, MouseEventArgs e)
    {
        if (!IsVisible || _window is not { ActualWidth: > 0, ActualHeight: > 0 } window)
        {
            return;
        }

        var at = e.GetPosition(window);
        _target = new Point(
            (0.5 - Math.Clamp(at.X / window.ActualWidth, 0, 1)) * 2 * (Overscan - 2),
            (0.5 - Math.Clamp(at.Y / window.ActualHeight, 0, 1)) * (Overscan - 2));
        if (!_moving)
        {
            _moving = true;
            CompositionTarget.Rendering += Drift;
        }
    }

    // Eases towards the pointer and stops listening once it has arrived, so an idle window costs nothing.
    private void Drift(object? sender, EventArgs e)
    {
        _shift.X += (_target.X - _shift.X) * 0.06;
        _shift.Y += (_target.Y - _shift.Y) * 0.06;
        if (Math.Abs(_target.X - _shift.X) + Math.Abs(_target.Y - _shift.Y) < 0.05)
        {
            StopMoving();
        }
    }

    private void StopMoving()
    {
        if (_moving)
        {
            _moving = false;
            CompositionTarget.Rendering -= Drift;
        }
    }
}
