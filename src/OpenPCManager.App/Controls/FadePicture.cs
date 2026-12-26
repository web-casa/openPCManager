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

        if (!Cache.TryGetValue(Source, out var image))
        {
            image = new BitmapImage(new Uri($"pack://application:,,,/openPCManager;component/Assets/Steps/{Source}.jpg"));
            image.Freeze();
            Cache[Source] = image;
        }

        Background = _front.Background;
        // The bright day pictures are turned down a little so they do not glare in the dark theme.
        var brush = new ImageBrush(image)
        {
            Stretch = Stretch.UniformToFill,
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
