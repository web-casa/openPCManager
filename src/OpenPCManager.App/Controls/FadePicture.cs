using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenPCManager.App.Controls;

/// <summary>An illustration that fills its frame and cross-fades when it changes. Decorative.</summary>
public sealed class FadePicture : Border
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(FadePicture),
        new PropertyMetadata(null, (d, _) => ((FadePicture)d).Show()));

    private static readonly Dictionary<string, BitmapImage> Cache = [];
    private readonly Border _front = new();

    public FadePicture()
    {
        IsHitTestVisible = false;
        Child = _front;
    }

    /// <summary>File name in Assets/Steps, without the extension.</summary>
    public string? Source
    {
        get => (string?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private void Show()
    {
        if (Source is null)
        {
            return;
        }

        // The step pictures belong to the sky world; other styles show their own banner, or a plain fill.
        var style = Palette.ActiveStyle;
        var path = style.Artwork.PackFolder switch
        {
            "Assets/Sky" => $"Assets/Steps/{Source}.jpg",
            { Length: > 0 } pack => $"{pack}/{(Palette.IsDark ? "night" : "day")}.jpg",
            _ => null,
        };
        if (path is null)
        {
            _front.Background = (Brush)FindResource("BrandSoftBrush");
            _front.CornerRadius = CornerRadius;
            _front.Child = new Image
            {
                Source = Art.ForStep(Source) as ImageSource,
                Width = 160,
                Height = 160,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            return;
        }

        _front.Child = null;

        if (!Cache.TryGetValue(path, out var image))
        {
            image = new BitmapImage(new Uri($"pack://application:,,,/openPCManager;component/{path}"));
            image.Freeze();
            Cache[path] = image;
        }

        Background = _front.Background;
        // The bright day pictures are turned down a little so they do not glare in the dark theme.
        var brush = new ImageBrush(image)
        {
            Stretch = Stretch.UniformToFill,
            AlignmentX = style.Artwork.PackFolder == "Assets/Sky" ? AlignmentX.Center : AlignmentX.Right,
            AlignmentY = AlignmentY.Bottom,
            Opacity = Palette.IsDark ? 0.78 : 1,
        };
        brush.Freeze();
        _front.Background = brush;
        _front.CornerRadius = CornerRadius;
        if (Background is not null)
        {
            Motion.Play(_front, OpacityProperty, 0, 1, Motion.Normal);
        }
    }
}
