using System.Windows;
using System.Windows.Media;
using OpenPCManager.Core.Theming;

namespace OpenPCManager.App;

/// <summary>
/// Every colour in the app. Colours are sourced from the active <see cref="ThemeStyleDefinition"/>
/// (built-in or validated external pack). Names starting with an upper-case WPF-UI key restyle its controls.
/// </summary>
public static class Palette
{
    private static readonly (string Key, string From)[] ControlKeys =
    [
        ("ApplicationBackgroundBrush", "Ground"),
        ("TextFillColorPrimaryBrush", "Ink"),
        ("TextFillColorSecondaryBrush", "InkSoft"),
        ("TextFillColorTertiaryBrush", "InkSoft"),
        ("TextPlaceholderColorBrush", "InkSoft"),
        ("CardBackgroundFillColorDefaultBrush", "Surface"),
        ("CardStrokeColorDefaultBrush", "Line"),
        ("ControlStrokeColorDefaultBrush", "Line"),
        ("ControlFillColorDefaultBrush", "Surface"),
        ("SubtleFillColorSecondaryBrush", "Selected"),
        ("SubtleFillColorTertiaryBrush", "Hover"),
    ];

    public static bool IsDark { get; private set; }

    public static ThemeStyleDefinition ActiveStyle { get; private set; } = ThemeStyleRegistry.Default;

    public static Color Brand(bool dark) => Get("Brand", dark);

    public static Color Get(string key, bool dark)
    {
        var tokens = dark ? ActiveStyle.Dark : ActiveStyle.Light;
        if (tokens.TryGetValue(key, out var hex))
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }

        var fallback = dark ? ThemeStyleRegistry.Default.Dark : ThemeStyleRegistry.Default.Light;
        if (fallback.TryGetValue(key, out var fbHex))
        {
            return (Color)ColorConverter.ConvertFromString(fbHex);
        }

        throw new KeyNotFoundException($"Unknown palette color key '{key}'.");
    }

    public static void Apply(ResourceDictionary target, bool dark) =>
        Apply(target, dark, SystemParameters.HighContrast, ActiveStyle);

    public static void Apply(ResourceDictionary target, bool dark, bool highContrast) =>
        Apply(target, dark, highContrast, ActiveStyle);

    public static void Apply(ResourceDictionary target, bool dark, bool highContrast, ThemeStyleDefinition? style)
    {
        // High contrast also drops a style's pictures, icons and shapes: they were not drawn for it.
        ActiveStyle = highContrast ? ThemeStyleRegistry.Default : style ?? ThemeStyleRegistry.Default;
        IsDark = dark;

        var tokens = dark ? ActiveStyle.Dark : ActiveStyle.Light;
        foreach (var (key, hex) in tokens.EnumeratePaletteEntries())
        {
            var color = highContrast ? Contrast(key) : (Color)ColorConverter.ConvertFromString(hex);
            target[key + "Brush"] = Freeze(color);
        }

        foreach (var (key, from) in ControlKeys)
        {
            target[key] = target[from + "Brush"];
        }

        var look = ActiveStyle.Look;
        target["CardRadius"] = new CornerRadius(look.CardRadius);
        target["ButtonRadius"] = new CornerRadius(look.ButtonRadius);
        target["DiscRadius"] = new CornerRadius(look.DiscRadius);
        target["DiscIcon"] = look.DiscIcon;
        target["CardBorder"] = new Thickness(look.CardBorder, look.CardBorder, look.CardBorder, look.CardBorder + look.CardDepth);
        target["TitleFont"] = new FontFamily(look.TitleFont);
    }

    // High contrast keeps only the user's own colours.
    private static Color Contrast(string key) => key switch
    {
        "Ground" or "Surface" or "Raised" or "Hover" or "Free" => SystemColors.WindowColor,
        "Selected" or "BrandSoft" or "GoodSoft" or "WarnSoft" or "DangerSoft" => SystemColors.WindowColor,
        "Brand" or "Clean" or "SelectedLine" => SystemColors.HighlightColor,
        "OnBrand" => SystemColors.HighlightTextColor,
        // Banners keep their white-on-picture treatment, as before.
        "OnArt" or "NavSelectedInk" or "NavDisc" or "ArtButton" => Colors.White,
        "ArtButtonInk" => Colors.Black,
        "OnArtHover" => Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF),
        "OnArtGlass" or "OnArtGlassHover" => Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF),
        "OnArtGlassLine" => Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF),
        "OnArtLine" => Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF),
        "NavMark" => Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF),
        // The disk map needs its parts to stay apart.
        "Review" => SystemColors.GrayTextColor,
        _ => SystemColors.WindowTextColor,
    };

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
