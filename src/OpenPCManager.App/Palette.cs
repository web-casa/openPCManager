using System.Windows;
using System.Windows.Media;

namespace OpenPCManager.App;

/// <summary>
/// Every colour in the app. Neutrals lean towards the brand blue, so surfaces and text belong to the
/// same sky as the illustrations. Names starting with an upper-case WPF-UI key restyle its controls.
/// </summary>
public static class Palette
{
    // Name, light, dark.
    private static readonly (string Key, string Light, string Dark)[] Colors =
    [
        ("Ground", "#F2F6FB", "#0B1422"),
        ("Surface", "#FFFFFF", "#121F32"),
        ("Raised", "#F7FAFD", "#182840"),
        ("Ink", "#0E1B2C", "#E8EFF8"),
        ("InkSoft", "#4F6078", "#A3B5CC"),
        ("Line", "#DDE6F0", "#20324C"),
        ("Hover", "#0C1458B8", "#12A9CBFF"),
        ("Selected", "#181769D2", "#267DB4FF"),
        // An outline around the selection, only for high contrast, where a tint cannot be seen.
        ("SelectedLine", "#00000000", "#00000000"),

        ("Brand", "#1769D2", "#1F6FDB"),
        // Text on a brand fill.
        ("OnBrand", "#FFFFFF", "#FFFFFF"),
        ("BrandInk", "#1257B5", "#86B9FF"),
        ("BrandSoft", "#E4EFFC", "#17315A"),

        ("Good", "#1E9E34", "#4CC38A"),
        ("GoodInk", "#12702A", "#6FD6A3"),
        ("GoodSoft", "#E1F4E5", "#123429"),
        ("Warn", "#C98600", "#F0B64A"),
        ("WarnInk", "#8A5200", "#F5C878"),
        ("WarnSoft", "#FCF0DA", "#3A2D14"),
        ("Danger", "#D13438", "#FF8A8A"),
        ("DangerInk", "#B3262B", "#FFA9A9"),
        ("DangerSoft", "#FCE7E7", "#40201F"),

        // Disk map, from "leave alone" to "can go".
        ("Used", "#A9B8CB", "#4C607C"),
        ("Review", "#86B7F2", "#3C73BC"),
        ("Clean", "#1769D2", "#69AAFF"),
        ("Free", "#E1E9F3", "#1C2D47"),
    ];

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

    public static Color Brand(bool dark) => Get("Brand", dark);

    public static Color Get(string key, bool dark)
    {
        var (_, light, night) = Colors.Single(c => c.Key == key);
        return (Color)ColorConverter.ConvertFromString(dark ? night : light);
    }

    public static void Apply(ResourceDictionary target, bool dark) => Apply(target, dark, SystemParameters.HighContrast);

    public static void Apply(ResourceDictionary target, bool dark, bool highContrast)
    {
        IsDark = dark;
        foreach (var (key, _, _) in Colors)
        {
            target[key + "Brush"] = Freeze(highContrast ? Contrast(key) : Get(key, dark));
        }

        foreach (var (key, from) in ControlKeys)
        {
            target[key] = target[from + "Brush"];
        }
    }

    // High contrast keeps only the user's own colours.
    private static Color Contrast(string key) => key switch
    {
        "Ground" or "Surface" or "Raised" or "Hover" or "Free" => SystemColors.WindowColor,
        "Selected" or "BrandSoft" or "GoodSoft" or "WarnSoft" or "DangerSoft" => SystemColors.WindowColor,
        "Brand" or "Clean" or "SelectedLine" => SystemColors.HighlightColor,
        "OnBrand" => SystemColors.HighlightTextColor,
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
