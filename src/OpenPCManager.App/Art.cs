using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OpenPCManager.Core.Theming;

namespace OpenPCManager.App;

/// <summary>
/// The feature icons of the active theme style: a picture from the style's own pack, the standard
/// pictures, or a flat system glyph. Decorative: the text beside them carries the meaning.
/// </summary>
public static class Art
{
    private const string Root = "pack://application:,,,/openPCManager;component/Assets/";

    /// <summary>File name of every icon, with the Segoe Fluent Icons code point the flat style draws instead.</summary>
    internal static readonly IReadOnlyDictionary<string, int> Glyphs = new Dictionary<string, int>
    {
        ["check"] = 0xE9D9, ["security"] = 0xEA18, ["clean"] = 0xEA99, ["boost"] = 0xEC4A,
        ["startup"] = 0xE7E8, ["uninstall"] = 0xE71D, ["leftovers"] = 0xEA86, ["history"] = 0xE81C,
        ["settings"] = 0xE713, ["files"] = 0xE74D, ["web"] = 0xE774, ["hardware"] = 0xE950,
        ["popups"] = 0xE737, ["contextmenu"] = 0xE8FD, ["services"] = 0xE912, ["toolbox"] = 0xEC7A,
        ["systemclean"] = 0xEDA2, ["tidy"] = 0xE8B7, ["similarimages"] = 0xEB9F, ["duplicates"] = 0xE8C8,
        ["dllpe"] = 0xF003, ["hosts"] = 0xE968, ["filehash"] = 0xE928, ["filelock"] = 0xE72E,
        ["runtimes"] = 0xE896, ["defenderadv"] = 0xE83D, ["envpath"] = 0xE943, ["updates"] = 0xE895,
    };

    private static readonly Dictionary<(int Glyph, Color Colour), DrawingImage> Drawn = [];

    public static object Check => Icon("check");
    public static object Security => Icon("security");
    public static object Clean => Icon("clean");
    public static object Boost => Icon("boost");
    public static object Startup => Icon("startup");
    public static object Uninstall => Icon("uninstall");
    public static object Leftovers => Icon("leftovers");
    public static object History => Icon("history");
    public static object Settings => Icon("settings");
    public static object Files => Icon("files");
    public static object Web => Icon("web");
    public static object Hardware => Icon("hardware");
    public static object Popups => Icon("popups");
    public static object ContextMenu => Icon("contextmenu");
    public static object Services => Icon("services");
    public static object Toolbox => Icon("toolbox");
    public static object SystemClean => Icon("systemclean");
    public static object Tidy => Icon("tidy");
    public static object SimilarImages => Icon("similarimages");
    public static object Duplicates => Icon("duplicates");
    public static object DllPe => Icon("dllpe");
    public static object Hosts => Icon("hosts");
    public static object FileHash => Icon("filehash");
    public static object FileLock => Icon("filelock");
    public static object Runtimes => Icon("runtimes");
    public static object DefenderAdv => Icon("defenderadv");
    public static object EnvPath => Icon("envpath");
    public static object Updates => Icon("updates");

    /// <summary>The icon that stands in for a wizard illustration in the flat style.</summary>
    internal static object ForStep(string step) => Icon(step switch
    {
        "step-check" => "check",
        "step-clean" => "clean",
        "step-startup" => "startup",
        _ => "security",
    });

    private static object Icon(string name) => Palette.ActiveStyle.Look.IconSet switch
    {
        ThemeShape.GlyphIcons => Glyph(Glyphs[name], Palette.Get("BrandInk", Palette.IsDark)),
        { } pack => $"{Root}Themes/{pack}/icons/{name}.png",
        null => $"{Root}Icons/{name}.png",
    };

    /// <summary>A flat glyph is redrawn in the header's ink; pictures are used as they are.</summary>
    internal static object OnHeader(object picture)
    {
        if (picture is not DrawingImage image)
        {
            return picture;
        }

        var glyph = Drawn.FirstOrDefault(p => ReferenceEquals(p.Value, image)).Key.Glyph;
        return glyph == 0 ? picture : Glyph(glyph, Palette.Get("OnArt", Palette.IsDark));
    }

    private static DrawingImage Glyph(int code, Color colour)
    {
        if (Drawn.TryGetValue((code, colour), out var cached))
        {
            return cached;
        }

        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        var face = new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var text = new FormattedText(char.ConvertFromUtf32(code), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 64, brush, 1.0);
        var shape = text.BuildGeometry(new Point(0, 0));
        var group = new DrawingGroup();
        // A fixed square keeps every glyph at the same size, whatever its own bounds are.
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(-6, -6, 76, 76))));
        group.Children.Add(new GeometryDrawing(brush, null, shape));
        group.Freeze();
        var drawn = new DrawingImage(group);
        drawn.Freeze();
        Drawn[(code, colour)] = drawn;
        return drawn;
    }
}
