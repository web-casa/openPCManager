namespace OpenPCManager.Core.Theming;

/// <summary>The built-in styles. Each one has its own colours, banner, icons and shapes.</summary>
public static partial class ThemeStyleRegistry
{
    public static IReadOnlyList<ThemeStyleDefinition> BuiltIn { get; } =
    [
        SkyBlue(),
        Clay(),
        Flat(),
        Ink(),
        Pixel(),
        Neon(),
        Aurora(),
        Botanical(),
        Riso(),
    ];

    // Status colours shared by the styles that do not need their own.
    private static ThemeColorTokens Day(
        string ground, string surface, string raised, string ink, string inkSoft, string line,
        string hover, string selected, string brand, string onBrand, string brandInk, string brandSoft,
        string used, string review, string clean, string free, string skyTint) => new(
        ground, surface, raised, ink, inkSoft, line, hover, selected, "#00000000",
        brand, onBrand, brandInk, brandSoft,
        "#1E9E34", "#12702A", "#E1F4E5", "#C98600", "#8A5200", "#FCF0DA", "#D13438", "#B3262B", "#FCE7E7",
        used, review, clean, free, skyTint);

    private static ThemeColorTokens Night(
        string ground, string surface, string raised, string ink, string inkSoft, string line,
        string hover, string selected, string brand, string onBrand, string brandInk, string brandSoft,
        string used, string review, string clean, string free, string skyTint) => new(
        ground, surface, raised, ink, inkSoft, line, hover, selected, "#00000000",
        brand, onBrand, brandInk, brandSoft,
        "#4CC38A", "#6FD6A3", "#123429", "#F0B64A", "#F5C878", "#3A2D14", "#FF8A8A", "#FFA9A9", "#40201F",
        used, review, clean, free, skyTint);

    private static ThemeArtworkSet Banner(string folder, string lightStart, string lightEnd, string darkStart, string darkEnd) =>
        new(folder, null, lightStart, lightEnd, darkStart, darkEnd);

    private static ThemeStyleDefinition Style(
        string id, string key, string name, string description, string primary, string secondary, string preview,
        ThemeColorTokens light, ThemeColorTokens dark, ThemeArtworkSet artwork, ThemeShape? shape = null) => new(
        id, $"ThemeStyle_{key}_Name", $"ThemeStyle_{key}_Desc", name, description, primary, secondary, preview,
        light, dark, artwork, true, shape);

    private static ThemeStyleDefinition SkyBlue() => Style(
        DefaultId, "SkyBlue", "Sky Blue", "Classic crisp blue sky & mountain landscape.", "#1769D2", "#69AAFF", "#F2F6FB",
        Day("#F2F6FB", "#FFFFFF", "#F7FAFD", "#0E1B2C", "#4F6078", "#DDE6F0", "#0C1458B8", "#181769D2",
            "#1769D2", "#FFFFFF", "#1257B5", "#E4EFFC", "#A9B8CB", "#86B7F2", "#1769D2", "#E1E9F3", "#0640A6"),
        Night("#0B1422", "#121F32", "#182840", "#E8EFF8", "#A3B5CC", "#20324C", "#12A9CBFF", "#267DB4FF",
            "#1F6FDB", "#FFFFFF", "#86B9FF", "#17315A", "#4C607C", "#3C73BC", "#69AAFF", "#1C2D47", "#081220")
            with { ArtButtonInk = "#1257B5" },
        Banner("Assets/Sky", "#0B4BB8", "#3E8AE8", "#08162B", "#173664"));

    private static ThemeStyleDefinition Clay() => Style(
        "clay", "Clay", "Clay House", "Soft clay, warm cream and chunky corners, matching the website.", "#2268CC", "#F6A85C", "#FFF6EA",
        Day("#FFF6EA", "#FFFDF9", "#FFF9F1", "#173058", "#51668C", "#F0DFC6", "#122268CC", "#1F2268CC",
            "#2268CC", "#FFFFFF", "#174F9E", "#DCEBFD", "#C9B9A4", "#6FB1F7", "#2268CC", "#F6E8D3", "#FFF1DC")
            with { OnArt = "#173058", NavDisc = "#FFFDF9", NavMark = "#FFFFFFFF", ArtButton = "#2268CC", ArtButtonInk = "#FFFFFF", OnArtGlass = "#D9FFFDF9", OnArtGlassLine = "#66173058", OnArtGlassHover = "#F5FFFDF9" },
        Night("#111B31", "#1B2946", "#223255", "#FFF4E4", "#B9C6E0", "#2F4269", "#18F6A85C", "#2CF6A85C",
            "#F6A85C", "#2A1503", "#FFC48C", "#3D2C22", "#5C6C8C", "#3F77BF", "#F6A85C", "#26365A", "#14203A")
            with { OnArt = "#FFF4E4", NavDisc = "#FFF6EA", ArtButton = "#FFF6EA", ArtButtonInk = "#173058" },
        Banner("Assets/Themes/clay", "#FFF1DC", "#FFE4C2", "#14203A", "#1F3157"),
        new ThemeShape(CardRadius: 22, ButtonRadius: 16, CardDepth: 3, DiscRadius: 17, IconSet: "clay"));

    private static ThemeStyleDefinition Flat() => Style(
        "flat", "Flat", "Plain Colour", "Solid colours and line icons, no pictures.", "#1769D2", "#9DC8F7", "#F3F4F6",
        Day("#F3F4F6", "#FFFFFF", "#F9FAFB", "#191919", "#5C5F66", "#E3E5E9", "#0C000000", "#141769D2",
            "#1769D2", "#FFFFFF", "#1257B5", "#E6F0FC", "#AAB0B9", "#9DC8F7", "#1769D2", "#E8EAED", "#1769D2")
            with { NavDisc = "#00FFFFFF", NavMark = "#FFFFFFFF", NavSelectedInk = "#1257B5", ArtButtonInk = "#1257B5" },
        Night("#1B1D21", "#24272D", "#2A2E35", "#E9EAEC", "#A2A7B0", "#353A42", "#10FFFFFF", "#2E519CED",
            "#2370CD", "#FFFFFF", "#7FBBF5", "#1E3350", "#50565F", "#3C6FA8", "#519CED", "#30343B", "#233246")
            with { NavDisc = "#00FFFFFF", NavMark = "#30FFFFFF", ArtButtonInk = "#1B4F8F" },
        Banner("", "#1769D2", "#1769D2", "#233246", "#233246"),
        new ThemeShape(CardRadius: 6, ButtonRadius: 4, DiscRadius: 6, IconSet: ThemeShape.GlyphIcons));

    private static ThemeStyleDefinition Ink() => Style(
        "ink", "Ink", "Ink Wash", "Rice paper, brush ink and a cinnabar seal.", "#B23A2B", "#1C1B19", "#F6F2E9",
        Day("#F6F2E9", "#FCFAF4", "#F9F6EE", "#1C1B19", "#5E5A52", "#DDD5C5", "#0E1C1B19", "#18B23A2B",
            "#B23A2B", "#FFFFFF", "#94281B", "#F4E1DB", "#B5AD9E", "#D89A8E", "#B23A2B", "#EAE4D6", "#F6F2E9")
            with { OnArt = "#1C1B19", NavDisc = "#00FFFFFF", NavMark = "#FFFCFAF4", ArtButton = "#B23A2B", ArtButtonInk = "#FFFFFF", OnArtGlass = "#CCFCFAF4", OnArtGlassLine = "#731C1B19", OnArtGlassHover = "#F2FCFAF4" },
        Night("#141312", "#1E1C1A", "#262320", "#EDE8DC", "#B0A99B", "#37332D", "#12EDE8DC", "#2CE0685A",
            "#E0685A", "#1F0906", "#F09385", "#3B201C", "#5F584E", "#8E463C", "#E0685A", "#2B2824", "#141312")
            with { OnArt = "#EDE8DC", NavDisc = "#00FFFFFF", ArtButton = "#EDE8DC", ArtButtonInk = "#94281B" },
        Banner("Assets/Themes/ink", "#F6F2E9", "#E9E2D2", "#141312", "#262320"),
        new ThemeShape(CardRadius: 3, ButtonRadius: 2, DiscRadius: 6, DiscIcon: 40, IconSet: "ink", TitleFont: "KaiTi, Microsoft YaHei UI"));

    private static ThemeStyleDefinition Pixel() => Style(
        "pixel", "Pixel", "Pixel Days", "Square corners and 16-bit icons.", "#3B5DC9", "#FFCD75", "#E9EEF7",
        Day("#E9EEF7", "#FFFFFF", "#F4F6FC", "#1A1C2C", "#4A5478", "#B7C1DB", "#143B5DC9", "#243B5DC9",
            "#3B5DC9", "#FFFFFF", "#2C479E", "#DDE5FA", "#94A0C0", "#41A6F6", "#3B5DC9", "#D9E0F0", "#29366F")
            with { NavDisc = "#FFF4F4F4", ArtButton = "#FFCD75", ArtButtonInk = "#1A1C2C" },
        Night("#1A1C2C", "#232742", "#2C3154", "#F4F4F4", "#AEB7D8", "#454C7A", "#1841A6F6", "#3041A6F6",
            "#41A6F6", "#0C1226", "#8CCBFF", "#1F355C", "#5B648F", "#2F6FAE", "#73EFF7", "#30365A", "#1A1C2C")
            with { NavDisc = "#FFF4F4F4", ArtButton = "#FFCD75", ArtButtonInk = "#1A1C2C" },
        Banner("Assets/Themes/pixel", "#29366F", "#3B5DC9", "#1A1C2C", "#29366F"),
        new ThemeShape(CardRadius: 0, ButtonRadius: 0, CardBorder: 2, CardDepth: 3, DiscRadius: 0, IconSet: "pixel", TitleFont: "Consolas, Microsoft YaHei UI"));

    private static ThemeStyleDefinition Neon() => Style(
        "neon", "Neon", "Neon Night", "Synthwave skyline and glowing tube icons.", "#B0136F", "#33E1ED", "#F3F1FA",
        Day("#F3F1FA", "#FFFFFF", "#F9F8FD", "#18122B", "#564D74", "#DCD6EE", "#10B0136F", "#1CB0136F",
            "#B0136F", "#FFFFFF", "#920D5B", "#FBE0EF", "#ADA5C8", "#E58BC0", "#B0136F", "#E6E2F4", "#2A0B4E")
            with { NavDisc = "#00FFFFFF", ArtButtonInk = "#920D5B" },
        Night("#0A0814", "#141024", "#1C1733", "#EDEBFF", "#ABA5D0", "#2F2857", "#1833E1ED", "#2A33E1ED",
            "#33E1ED", "#03191C", "#7CF0F7", "#10323D", "#4F487A", "#1F8C99", "#33E1ED", "#241E42", "#0A0814")
            with { NavDisc = "#00FFFFFF", ArtButton = "#33E1ED", ArtButtonInk = "#03191C" },
        Banner("Assets/Themes/neon", "#2A0B4E", "#7A1466", "#0A0814", "#231245"),
        new ThemeShape(CardRadius: 10, ButtonRadius: 8, DiscRadius: 12, DiscIcon: 42, IconSet: "neon"));

    private static ThemeStyleDefinition Aurora() => Style(
        "aurora", "Aurora", "Aurora Glass", "Frosted glass icons over flowing colour.", "#4F46E5", "#2DD4BF", "#F2F4FB",
        Day("#F2F4FB", "#FFFFFF", "#F8F9FE", "#141A33", "#4D5578", "#DEE2F3", "#104F46E5", "#1C4F46E5",
            "#4F46E5", "#FFFFFF", "#3F37C0", "#E7E6FD", "#A7ACCB", "#9D97F2", "#4F46E5", "#E4E7F5", "#26287A")
            with { ArtButtonInk = "#3F37C0" },
        Night("#0E1024", "#181B36", "#202446", "#EEF0FF", "#A9AFD6", "#2C3160", "#188B8CF9", "#2C8B8CF9",
            "#8B8CF9", "#0E1024", "#B4B5FF", "#262A5C", "#4C5288", "#5658B8", "#2DD4BF", "#242850", "#0E1024")
            with { ArtButtonInk = "#3F37C0" },
        Banner("Assets/Themes/aurora", "#26287A", "#4A3AA8", "#0E1024", "#1E2050"),
        new ThemeShape(CardRadius: 18, ButtonRadius: 14, DiscRadius: 16, DiscIcon: 35, IconSet: "aurora"));

    private static ThemeStyleDefinition Botanical() => Style(
        "botanical", "Botanical", "Botanical", "Watercolour plants and field-journal badges.", "#3E6B3A", "#C9764A", "#F4F1E8",
        Day("#F4F1E8", "#FDFBF5", "#F9F7EF", "#22301F", "#53604C", "#DCD8C6", "#103E6B3A", "#1C3E6B3A",
            "#3E6B3A", "#FFFFFF", "#2F552C", "#E3EDDB", "#A9AF9B", "#9CC58A", "#3E6B3A", "#E7E4D5", "#F4F1E8")
            with { OnArt = "#22301F", NavDisc = "#00FFFFFF", NavMark = "#FFFDFBF5", ArtButton = "#3E6B3A", ArtButtonInk = "#FFFFFF", OnArtGlass = "#D4FDFBF5", OnArtGlassLine = "#7322301F", OnArtGlassHover = "#F5FDFBF5" },
        Night("#121A13", "#1B261C", "#233024", "#E8EFE0", "#A9B8A2", "#304231", "#149CC58A", "#2A9CC58A",
            "#9CC58A", "#10200F", "#BCDCAE", "#25391F", "#4F6150", "#5B8550", "#9CC58A", "#273428", "#121A13")
            with { OnArt = "#E8EFE0", NavDisc = "#00FFFFFF", ArtButton = "#E8EFE0", ArtButtonInk = "#2F552C" },
        Banner("Assets/Themes/botanical", "#F4F1E8", "#E6E6D2", "#121A13", "#233024"),
        new ThemeShape(CardRadius: 14, ButtonRadius: 18, DiscRadius: 23, DiscIcon: 44, IconSet: "botanical", TitleFont: "Georgia, KaiTi, Microsoft YaHei UI"));

    private static ThemeStyleDefinition Riso() => Style(
        "riso", "Riso", "Riso Poster", "Three bold inks, hard edges and die-cut stickers.", "#2A45D4", "#FF4F64", "#F4EFE2",
        Day("#F4EFE2", "#FFFCF3", "#FBF7EC", "#171A3D", "#454973", "#171A3D", "#142A45D4", "#242A45D4",
            "#2A45D4", "#FFFFFF", "#1F35AD", "#DFE3FA", "#A6A7BC", "#FF8D9A", "#2A45D4", "#E8E2D0", "#F4EFE2")
            with { OnArt = "#171A3D", NavDisc = "#00FFFFFF", NavMark = "#FFFFD23F", ArtButton = "#FFD23F", ArtButtonInk = "#171A3D", OnArtGlass = "#EBFFFCF3", OnArtGlassLine = "#FF171A3D", OnArtGlassHover = "#FFFFFCF3" },
        Night("#12142F", "#1D2048", "#262A5C", "#F4EFE2", "#B4B6DC", "#7D84C4", "#18FF4F64", "#2CFF4F64",
            "#FF6B7C", "#26060B", "#FF98A4", "#48223C", "#565A8C", "#B8485C", "#FFD23F", "#2A2E62", "#171A3D")
            with { OnArt = "#F4EFE2", NavDisc = "#00FFFFFF", ArtButton = "#FFD23F", ArtButtonInk = "#171A3D" },
        Banner("Assets/Themes/riso", "#F4EFE2", "#FFE9A8", "#171A3D", "#2A2E62"),
        new ThemeShape(CardRadius: 4, ButtonRadius: 0, CardBorder: 2, CardDepth: 3, DiscRadius: 4, DiscIcon: 42, IconSet: "riso"));
}
