using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenPCManager.Core.Theming;

/// <summary>Semantic colour tokens for a single polarity (Light or Dark) of a theme style.</summary>
public sealed record ThemeColorTokens(
    string Ground,
    string Surface,
    string Raised,
    string Ink,
    string InkSoft,
    string Line,
    string Hover,
    string Selected,
    string SelectedLine,
    string Brand,
    string OnBrand,
    string BrandInk,
    string BrandSoft,
    string Good,
    string GoodInk,
    string GoodSoft,
    string Warn,
    string WarnInk,
    string WarnSoft,
    string Danger,
    string DangerInk,
    string DangerSoft,
    string Used,
    string Review,
    string Clean,
    string Free,
    string SkyTint)
{
    public IEnumerable<(string Key, string Hex)> EnumeratePaletteEntries()
    {
        yield return ("Ground", Ground);
        yield return ("Surface", Surface);
        yield return ("Raised", Raised);
        yield return ("Ink", Ink);
        yield return ("InkSoft", InkSoft);
        yield return ("Line", Line);
        yield return ("Hover", Hover);
        yield return ("Selected", Selected);
        yield return ("SelectedLine", SelectedLine);
        yield return ("Brand", Brand);
        yield return ("OnBrand", OnBrand);
        yield return ("BrandInk", BrandInk);
        yield return ("BrandSoft", BrandSoft);
        yield return ("Good", Good);
        yield return ("GoodInk", GoodInk);
        yield return ("GoodSoft", GoodSoft);
        yield return ("Warn", Warn);
        yield return ("WarnInk", WarnInk);
        yield return ("WarnSoft", WarnSoft);
        yield return ("Danger", Danger);
        yield return ("DangerInk", DangerInk);
        yield return ("DangerSoft", DangerSoft);
        yield return ("Used", Used);
        yield return ("Review", Review);
        yield return ("Clean", Clean);
        yield return ("Free", Free);
    }

    public bool TryGetValue(string key, out string hex)
    {
        hex = key switch
        {
            "Ground" => Ground,
            "Surface" => Surface,
            "Raised" => Raised,
            "Ink" => Ink,
            "InkSoft" => InkSoft,
            "Line" => Line,
            "Hover" => Hover,
            "Selected" => Selected,
            "SelectedLine" => SelectedLine,
            "Brand" => Brand,
            "OnBrand" => OnBrand,
            "BrandInk" => BrandInk,
            "BrandSoft" => BrandSoft,
            "Good" => Good,
            "GoodInk" => GoodInk,
            "GoodSoft" => GoodSoft,
            "Warn" => Warn,
            "WarnInk" => WarnInk,
            "WarnSoft" => WarnSoft,
            "Danger" => Danger,
            "DangerInk" => DangerInk,
            "DangerSoft" => DangerSoft,
            "Used" => Used,
            "Review" => Review,
            "Clean" => Clean,
            "Free" => Free,
            "SkyTint" => SkyTint,
            _ => "",
        };
        return hex.Length > 0;
    }

    public bool AllHexValid() =>
        ThemeStyleRegistry.IsValidHex(SkyTint)
        && EnumeratePaletteEntries().All(p => ThemeStyleRegistry.IsValidHex(p.Hex));
}

/// <summary>Artwork pack location and gradient fallback colours for <c>SkyScene</c>.</summary>
public sealed record ThemeArtworkSet(
    string? PackFolder,
    string? ExternalFolder,
    string FallbackLightStart,
    string FallbackLightEnd,
    string FallbackDarkStart,
    string FallbackDarkEnd,
    double ShadeOpacity = 0.72,
    double VeilOpacity = 0.42);

/// <summary>Complete definition of a selectable theme style (colours + hero artwork).</summary>
public sealed record ThemeStyleDefinition(
    string Id,
    string NameKey,
    string DescriptionKey,
    string FallbackName,
    string FallbackDescription,
    string PreviewPrimaryHex,
    string PreviewSecondaryHex,
    string PreviewSurfaceHex,
    ThemeColorTokens Light,
    ThemeColorTokens Dark,
    ThemeArtworkSet Artwork,
    bool IsBuiltIn = true);

/// <summary>JSON schema for optional user/community theme packs stored under <c>%LocalAppData%\openPCManager\themes\&lt;id&gt;\theme.json</c>.</summary>
public sealed record ExternalThemePackManifest(
    string Id,
    string Name,
    string? Description,
    string PreviewPrimaryHex,
    string PreviewSecondaryHex,
    string PreviewSurfaceHex,
    ThemeColorTokens Light,
    ThemeColorTokens Dark,
    string? FallbackLightStart = null,
    string? FallbackLightEnd = null,
    string? FallbackDarkStart = null,
    string? FallbackDarkEnd = null,
    double ShadeOpacity = 0.72,
    double VeilOpacity = 0.42);

/// <summary>
/// Built-in theme style catalog and safe loader for optional external theme packs.
/// Built-in themes render gracefully with gradient fallbacks until matching image files are added.
/// </summary>
public static partial class ThemeStyleRegistry
{
    public const string DefaultId = "sky-blue";
    public const int MaxExternalPacks = 24;
    public const long MaxManifestBytes = 256 * 1024;
    public const long MaxArtworkFileBytes = 10L * 1024 * 1024;

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        MaxDepth = 8,
    };

    public static string DefaultExternalThemesDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager", "themes");

    [GeneratedRegex("^[a-z0-9][a-z0-9\\-]{1,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidIdRegex();

    [GeneratedRegex("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidHexRegex();

    public static bool IsValidId(string? id) =>
        !string.IsNullOrEmpty(id) && ValidIdRegex().IsMatch(id);

    public static bool IsValidHex(string? hex) =>
        !string.IsNullOrEmpty(hex) && ValidHexRegex().IsMatch(hex);

    public static ThemeStyleDefinition Default => BuiltIn[0];

    public static IReadOnlyList<ThemeStyleDefinition> BuiltIn { get; } =
    [
        new(
            Id: "sky-blue",
            NameKey: "ThemeStyle_SkyBlue_Name",
            DescriptionKey: "ThemeStyle_SkyBlue_Desc",
            FallbackName: "Sky Blue",
            FallbackDescription: "Classic crisp blue sky & mountain landscape.",
            PreviewPrimaryHex: "#1769D2",
            PreviewSecondaryHex: "#69AAFF",
            PreviewSurfaceHex: "#F2F6FB",
            Light: new(
                Ground: "#F2F6FB", Surface: "#FFFFFF", Raised: "#F7FAFD",
                Ink: "#0E1B2C", InkSoft: "#4F6078", Line: "#DDE6F0",
                Hover: "#0C1458B8", Selected: "#181769D2", SelectedLine: "#00000000",
                Brand: "#1769D2", OnBrand: "#FFFFFF", BrandInk: "#1257B5", BrandSoft: "#E4EFFC",
                Good: "#1E9E34", GoodInk: "#12702A", GoodSoft: "#E1F4E5",
                Warn: "#C98600", WarnInk: "#8A5200", WarnSoft: "#FCF0DA",
                Danger: "#D13438", DangerInk: "#B3262B", DangerSoft: "#FCE7E7",
                Used: "#A9B8CB", Review: "#86B7F2", Clean: "#1769D2", Free: "#E1E9F3",
                SkyTint: "#0640A6"),
            Dark: new(
                Ground: "#0B1422", Surface: "#121F32", Raised: "#182840",
                Ink: "#E8EFF8", InkSoft: "#A3B5CC", Line: "#20324C",
                Hover: "#12A9CBFF", Selected: "#267DB4FF", SelectedLine: "#00000000",
                Brand: "#1F6FDB", OnBrand: "#FFFFFF", BrandInk: "#86B9FF", BrandSoft: "#17315A",
                Good: "#4CC38A", GoodInk: "#6FD6A3", GoodSoft: "#123429",
                Warn: "#F0B64A", WarnInk: "#F5C878", WarnSoft: "#3A2D14",
                Danger: "#FF8A8A", DangerInk: "#FFA9A9", DangerSoft: "#40201F",
                Used: "#4C607C", Review: "#3C73BC", Clean: "#69AAFF", Free: "#1C2D47",
                SkyTint: "#081220"),
            Artwork: new(
                PackFolder: "Assets/Sky",
                ExternalFolder: null,
                FallbackLightStart: "#0B4BB8",
                FallbackLightEnd: "#3E8AE8",
                FallbackDarkStart: "#08162B",
                FallbackDarkEnd: "#173664")),

        new(
            Id: "emerald-forest",
            NameKey: "ThemeStyle_Emerald_Name",
            DescriptionKey: "ThemeStyle_Emerald_Desc",
            FallbackName: "Emerald Forest",
            FallbackDescription: "Calm mint-slate neutrals with deep emerald accents.",
            PreviewPrimaryHex: "#0F8A6B",
            PreviewSecondaryHex: "#44C7A2",
            PreviewSurfaceHex: "#F1F7F5",
            Light: new(
                Ground: "#F1F7F5", Surface: "#FFFFFF", Raised: "#F6FBF9",
                Ink: "#0E2420", InkSoft: "#46635D", Line: "#D6E6E1",
                Hover: "#0C0F8A6B", Selected: "#1A0F8A6B", SelectedLine: "#00000000",
                Brand: "#0F8A6B", OnBrand: "#FFFFFF", BrandInk: "#0B6B53", BrandSoft: "#DFF4EE",
                Good: "#1E9E34", GoodInk: "#12702A", GoodSoft: "#E1F4E5",
                Warn: "#C98600", WarnInk: "#8A5200", WarnSoft: "#FCF0DA",
                Danger: "#D13438", DangerInk: "#B3262B", DangerSoft: "#FCE7E7",
                Used: "#9FB8B1", Review: "#6CC9AF", Clean: "#0F8A6B", Free: "#DFECE8",
                SkyTint: "#064C3B"),
            Dark: new(
                Ground: "#0A1714", Surface: "#11241F", Raised: "#173029",
                Ink: "#E6F4F0", InkSoft: "#9CBAB2", Line: "#1F3D35",
                Hover: "#1444C7A2", Selected: "#282EC49A", SelectedLine: "#00000000",
                Brand: "#2EC49A", OnBrand: "#072019", BrandInk: "#76E2C3", BrandSoft: "#133B31",
                Good: "#4CC38A", GoodInk: "#6FD6A3", GoodSoft: "#123429",
                Warn: "#F0B64A", WarnInk: "#F5C878", WarnSoft: "#3A2D14",
                Danger: "#FF8A8A", DangerInk: "#FFA9A9", DangerSoft: "#40201F",
                Used: "#4B6B63", Review: "#2D8A70", Clean: "#44C7A2", Free: "#1B332C",
                SkyTint: "#061A15"),
            Artwork: new(
                PackFolder: "Assets/Themes/emerald-forest",
                ExternalFolder: null,
                FallbackLightStart: "#0B5E4A",
                FallbackLightEnd: "#2FA183",
                FallbackDarkStart: "#071E18",
                FallbackDarkEnd: "#134739")),

        new(
            Id: "sunset-amber",
            NameKey: "ThemeStyle_Amber_Name",
            DescriptionKey: "ThemeStyle_Amber_Desc",
            FallbackName: "Sunset Amber",
            FallbackDescription: "Warm dusk tones with balanced sand and slate surfaces.",
            PreviewPrimaryHex: "#C9601E",
            PreviewSecondaryHex: "#F2A154",
            PreviewSurfaceHex: "#FBF5F0",
            Light: new(
                Ground: "#FBF5F0", Surface: "#FFFFFF", Raised: "#FDF9F6",
                Ink: "#2B1910", InkSoft: "#6E5447", Line: "#ECDFD4",
                Hover: "#0EC9601E", Selected: "#1AC9601E", SelectedLine: "#00000000",
                Brand: "#C9601E", OnBrand: "#FFFFFF", BrandInk: "#A14912", BrandSoft: "#FBE9DC",
                Good: "#1E9E34", GoodInk: "#12702A", GoodSoft: "#E1F4E5",
                Warn: "#C98600", WarnInk: "#8A5200", WarnSoft: "#FCF0DA",
                Danger: "#C93038", DangerInk: "#A62027", DangerSoft: "#FCE7E7",
                Used: "#C5B0A2", Review: "#F0AE78", Clean: "#C9601E", Free: "#F0E4DB",
                SkyTint: "#6B2E0D"),
            Dark: new(
                Ground: "#1A120E", Surface: "#251A14", Raised: "#30221B",
                Ink: "#F8ECE4", InkSoft: "#C7AEA0", Line: "#423026",
                Hover: "#18F29B4B", Selected: "#2CE58A3C", SelectedLine: "#00000000",
                Brand: "#F29B4B", OnBrand: "#261307", BrandInk: "#FFC087", BrandSoft: "#422714",
                Good: "#4CC38A", GoodInk: "#6FD6A3", GoodSoft: "#123429",
                Warn: "#F0B64A", WarnInk: "#F5C878", WarnSoft: "#3A2D14",
                Danger: "#FF8A8A", DangerInk: "#FFA9A9", DangerSoft: "#40201F",
                Used: "#6F584B", Review: "#B06E3A", Clean: "#F29B4B", Free: "#34251E",
                SkyTint: "#20120A"),
            Artwork: new(
                PackFolder: "Assets/Themes/sunset-amber",
                ExternalFolder: null,
                FallbackLightStart: "#8A3B12",
                FallbackLightEnd: "#DC7A38",
                FallbackDarkStart: "#24130B",
                FallbackDarkEnd: "#5A2C16")),

        new(
            Id: "midnight-violet",
            NameKey: "ThemeStyle_Violet_Name",
            DescriptionKey: "ThemeStyle_Violet_Desc",
            FallbackName: "Midnight Violet",
            FallbackDescription: "Soft lavender-slate daylight paired with deep indigo dusk.",
            PreviewPrimaryHex: "#6247D6",
            PreviewSecondaryHex: "#9B85FF",
            PreviewSurfaceHex: "#F4F2FC",
            Light: new(
                Ground: "#F4F2FC", Surface: "#FFFFFF", Raised: "#F8F7FD",
                Ink: "#1B1633", InkSoft: "#59527A", Line: "#E1DCF2",
                Hover: "#0E6247D6", Selected: "#1A6247D6", SelectedLine: "#00000000",
                Brand: "#6247D6", OnBrand: "#FFFFFF", BrandInk: "#4B32B8", BrandSoft: "#ECE8FC",
                Good: "#1E9E34", GoodInk: "#12702A", GoodSoft: "#E1F4E5",
                Warn: "#C98600", WarnInk: "#8A5200", WarnSoft: "#FCF0DA",
                Danger: "#D13438", DangerInk: "#B3262B", DangerSoft: "#FCE7E7",
                Used: "#AFA9CC", Review: "#A594F5", Clean: "#6247D6", Free: "#E6E2F5",
                SkyTint: "#2B1B6E"),
            Dark: new(
                Ground: "#100D1E", Surface: "#18142C", Raised: "#211C3B",
                Ink: "#EFEBF9", InkSoft: "#B3AAD1", Line: "#2E2750",
                Hover: "#189B85FF", Selected: "#2A8C74F5", SelectedLine: "#00000000",
                Brand: "#9B85FF", OnBrand: "#16102E", BrandInk: "#C3B5FF", BrandSoft: "#2C2258",
                Good: "#4CC38A", GoodInk: "#6FD6A3", GoodSoft: "#123429",
                Warn: "#F0B64A", WarnInk: "#F5C878", WarnSoft: "#3A2D14",
                Danger: "#FF8A8A", DangerInk: "#FFA9A9", DangerSoft: "#40201F",
                Used: "#574E7D", Review: "#6653BA", Clean: "#9B85FF", Free: "#262044",
                SkyTint: "#120D29"),
            Artwork: new(
                PackFolder: "Assets/Themes/midnight-violet",
                ExternalFolder: null,
                FallbackLightStart: "#3C2699",
                FallbackLightEnd: "#7C63E8",
                FallbackDarkStart: "#130D2E",
                FallbackDarkEnd: "#31236B")),
    ];

    public static IReadOnlyList<ThemeStyleDefinition> GetAll(string? externalDir = null)
    {
        var result = new List<ThemeStyleDefinition>(BuiltIn);
        if (string.IsNullOrWhiteSpace(externalDir))
        {
            return result;
        }

        var seen = new HashSet<string>(BuiltIn.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var pack in LoadExternalPacks(externalDir))
        {
            if (seen.Add(pack.Id))
            {
                result.Add(pack);
            }
        }

        return result;
    }

    public static ThemeStyleDefinition Resolve(string? id, string? externalDir = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return Default;
        }

        var trimmed = id.Trim();
        var match = GetAll(externalDir).FirstOrDefault(t => string.Equals(t.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        return match ?? Default;
    }

    /// <summary>Loads validated external theme packs safely (no reparse points, no path traversal, bounded count &amp; size).</summary>
    public static IReadOnlyList<ThemeStyleDefinition> LoadExternalPacks(string directory)
    {
        var packs = new List<ThemeStyleDefinition>();
        try
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory) || IsReparsePoint(directory))
            {
                return packs;
            }

            var rootFull = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            foreach (var subDir in Directory.EnumerateDirectories(directory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                if (packs.Count >= MaxExternalPacks)
                {
                    break;
                }

                if (IsReparsePoint(subDir))
                {
                    continue;
                }

                var subFull = Path.GetFullPath(subDir);
                if (!subFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var manifestPath = Path.Combine(subFull, "theme.json");
                if (!File.Exists(manifestPath) || IsReparsePoint(manifestPath))
                {
                    continue;
                }

                var info = new FileInfo(manifestPath);
                if (info.Length <= 0 || info.Length > MaxManifestBytes)
                {
                    continue;
                }

                ExternalThemePackManifest? manifest;
                try
                {
                    manifest = JsonSerializer.Deserialize<ExternalThemePackManifest>(File.ReadAllText(manifestPath), ManifestJsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (manifest is null
                    || !IsValidId(manifest.Id)
                    || string.IsNullOrWhiteSpace(manifest.Name)
                    || manifest.Name.Length > 64
                    || !IsValidHex(manifest.PreviewPrimaryHex)
                    || !IsValidHex(manifest.PreviewSecondaryHex)
                    || !IsValidHex(manifest.PreviewSurfaceHex)
                    || manifest.Light is null || !manifest.Light.AllHexValid()
                    || manifest.Dark is null || !manifest.Dark.AllHexValid())
                {
                    continue;
                }

                var folderName = Path.GetFileName(subFull);
                if (!string.Equals(folderName, manifest.Id, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var lightStart = IsValidHex(manifest.FallbackLightStart) ? manifest.FallbackLightStart! : manifest.PreviewPrimaryHex;
                var lightEnd = IsValidHex(manifest.FallbackLightEnd) ? manifest.FallbackLightEnd! : manifest.PreviewSecondaryHex;
                var darkStart = IsValidHex(manifest.FallbackDarkStart) ? manifest.FallbackDarkStart! : manifest.Dark.Ground;
                var darkEnd = IsValidHex(manifest.FallbackDarkEnd) ? manifest.FallbackDarkEnd! : manifest.Dark.BrandSoft;

                packs.Add(new ThemeStyleDefinition(
                    Id: manifest.Id,
                    NameKey: "",
                    DescriptionKey: "",
                    FallbackName: manifest.Name.Trim(),
                    FallbackDescription: (manifest.Description ?? "").Trim(),
                    PreviewPrimaryHex: manifest.PreviewPrimaryHex,
                    PreviewSecondaryHex: manifest.PreviewSecondaryHex,
                    PreviewSurfaceHex: manifest.PreviewSurfaceHex,
                    Light: manifest.Light,
                    Dark: manifest.Dark,
                    Artwork: new ThemeArtworkSet(
                        PackFolder: null,
                        ExternalFolder: subFull,
                        FallbackLightStart: lightStart,
                        FallbackLightEnd: lightEnd,
                        FallbackDarkStart: darkStart,
                        FallbackDarkEnd: darkEnd,
                        ShadeOpacity: Math.Clamp(manifest.ShadeOpacity, 0.2, 0.95),
                        VeilOpacity: Math.Clamp(manifest.VeilOpacity, 0.0, 0.95)),
                    IsBuiltIn: false));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return packs;
        }

        return packs;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }
}
