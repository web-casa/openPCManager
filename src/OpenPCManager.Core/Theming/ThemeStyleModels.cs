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
    string SkyTint,
    // Optional, for themes whose banner is light or whose navigation is flat.
    string OnArt = "#FFFFFF",
    string NavDisc = "#F7FFFFFF",
    string NavMark = "",
    string NavSelectedInk = "",
    string ArtButton = "#FFFFFF",
    string ArtButtonInk = "",
    string OnArtGlass = "",
    string OnArtGlassLine = "",
    string OnArtGlassHover = "")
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
        yield return ("OnArt", OnArt);
        yield return ("OnArtHover", WithAlpha(OnArt, "1F"));
        yield return ("OnArtGlass", OnArtGlass.Length > 0 ? OnArtGlass : WithAlpha(OnArt, "24"));
        yield return ("OnArtGlassLine", OnArtGlassLine.Length > 0 ? OnArtGlassLine : WithAlpha(OnArt, "66"));
        yield return ("OnArtGlassHover", OnArtGlassHover.Length > 0 ? OnArtGlassHover : WithAlpha(OnArt, "24"));
        yield return ("OnArtLine", WithAlpha(OnArt, "4D"));
        yield return ("NavDisc", NavDisc);
        yield return ("NavMark", NavMark.Length > 0 ? NavMark : WithAlpha(OnArt, "2E"));
        yield return ("NavSelectedInk", NavSelectedInk.Length > 0 ? NavSelectedInk : OnArt);
        yield return ("ArtButton", ArtButton);
        yield return ("ArtButtonInk", ArtButtonInk.Length > 0 ? ArtButtonInk : BrandInk);
    }

    private static string WithAlpha(string hex, string alpha) =>
        ThemeStyleRegistry.IsValidHex(hex) ? "#" + alpha + hex[^6..] : hex;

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
            "OnArt" => OnArt,
            "NavDisc" => NavDisc,
            _ => EnumeratePaletteEntries().FirstOrDefault(p => p.Key == key).Hex ?? "",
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

/// <summary>
/// The parts of a style that are not colours. <paramref name="IconSet"/> is null for the standard icons,
/// <see cref="GlyphIcons"/> for flat system glyphs, or the folder name of a pack under Assets/Themes.
/// </summary>
public sealed record ThemeShape(
    double CardRadius = 12,
    double ButtonRadius = 8,
    double CardBorder = 1,
    double CardDepth = 0,
    double DiscRadius = 23,
    // Icons that bring their own tile or badge sit on no disc and are drawn larger.
    double DiscIcon = 33,
    string? IconSet = null,
    string TitleFont = "Segoe UI, Microsoft YaHei UI")
{
    public const string GlyphIcons = "glyph";
}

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
    bool IsBuiltIn = true,
    ThemeShape? Shape = null)
{
    public ThemeShape Look => Shape ?? new ThemeShape();
}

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
