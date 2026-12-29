using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenPCManager.Core.Theming;

namespace OpenPCManager.App.Controls;

/// <summary>An illustration that fills its frame and cross-fades when it changes. Decorative.</summary>
public sealed class FadePicture : Border
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(FadePicture),
        new PropertyMetadata(null, (d, _) => ((FadePicture)d).Show()));

    private const int MaxCacheEntries = 2;
    private const int MaxPackDecodeWidth = 540;

    private static readonly Dictionary<string, BitmapImage> Cache = [];
    private static readonly List<string> CacheOrder = [];
    private readonly Border _front = new();

    public static void ClearCache()
    {
        Cache.Clear();
        CacheOrder.Clear();
    }

    private static void PutCache(string key, BitmapImage image)
    {
        CacheOrder.Remove(key);
        CacheOrder.Add(key);
        Cache[key] = image;
        while (CacheOrder.Count > MaxCacheEntries)
        {
            var oldest = CacheOrder[0];
            CacheOrder.RemoveAt(0);
            Cache.Remove(oldest);
        }
    }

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
        var dark = Palette.IsDark;
        BitmapImage? image = null;
        var isSky = style.Artwork.PackFolder == "Assets/Sky";

        if (!string.IsNullOrWhiteSpace(style.Artwork.ExternalFolder))
        {
            image = TryLoadExternalBanner(style.Artwork.ExternalFolder, dark ? "night" : "day");
        }
        else
        {
            var path = style.Artwork.PackFolder switch
            {
                "Assets/Sky" => $"Assets/Steps/{Source}.jpg",
                { Length: > 0 } pack => $"{pack}/{(dark ? "night" : "day")}.jpg",
                _ => null,
            };
            if (path is not null)
            {
                if (!Cache.TryGetValue(path, out image))
                {
                    image = new BitmapImage();
                    image.BeginInit();
                    image.UriSource = new Uri($"pack://application:,,,/openPCManager;component/{path}");
                    image.DecodePixelWidth = MaxPackDecodeWidth;
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.EndInit();
                    image.Freeze();
                    PutCache(path, image);
                }
            }
        }

        if (image is null)
        {
            _front.Background = (Brush)FindResource("BrandSoftBrush");
            _front.CornerRadius = CornerRadius;
            var fallbackIcon = Art.ForStep(Source);
            ImageSource? fallbackSource = fallbackIcon switch
            {
                ImageSource img => img,
                string uriText => LoadPackImage(uriText),
                _ => null,
            };
            _front.Child = fallbackSource is null ? null : new Image
            {
                Source = fallbackSource,
                Width = 160,
                Height = 160,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            return;
        }

        _front.Child = null;
        Background = _front.Background;
        // The bright day pictures are turned down a little so they do not glare in the dark theme.
        var brush = new ImageBrush(image)
        {
            Stretch = Stretch.UniformToFill,
            AlignmentX = isSky ? AlignmentX.Center : AlignmentX.Right,
            AlignmentY = AlignmentY.Bottom,
            Opacity = dark ? 0.78 : 1,
        };
        brush.Freeze();
        _front.Background = brush;
        _front.CornerRadius = CornerRadius;
        if (Background is not null)
        {
            Motion.Play(_front, OpacityProperty, 0, 1, Motion.Normal);
        }
    }

    private static BitmapImage? LoadPackImage(string packUri)
    {
        if (Cache.TryGetValue(packUri, out var cached))
        {
            return cached;
        }

        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.UriSource = new Uri(packUri);
            img.DecodePixelWidth = 320;
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            img.Freeze();
            PutCache(packUri, img);
            return img;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }

    private static BitmapImage? TryLoadExternalBanner(string externalFolder, string stem)
    {
        var cacheKey = $"ext|{externalFolder}|{stem}";
        if (Cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        try
        {
            var dirFull = Path.GetFullPath(externalFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            foreach (var ext in new[] { ".jpg", ".png" })
            {
                var candidate = Path.GetFullPath(Path.Combine(externalFolder, stem + ext));
                if (!candidate.StartsWith(dirFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
                {
                    continue;
                }

                if ((File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                var info = new FileInfo(candidate);
                if (info.Length <= 0 || info.Length > ThemeStyleRegistry.MaxArtworkFileBytes)
                {
                    continue;
                }

                using var fs = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read);
                var probe = BitmapFrame.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (probe.PixelWidth <= 0 || probe.PixelHeight <= 0
                    || probe.PixelWidth > 8192 || probe.PixelHeight > 8192
                    || (long)probe.PixelWidth * probe.PixelHeight > 33_554_432L)
                {
                    continue;
                }

                fs.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.StreamSource = fs;
                if (probe.PixelWidth > 1920)
                {
                    image.DecodePixelWidth = 1920;
                }

                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                PutCache(cacheKey, image);
                return image;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }

        return null;
    }
}
