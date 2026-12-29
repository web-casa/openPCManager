using System.Globalization;
using OpenPCManager.Core.Theming;
using Xunit;

namespace OpenPCManager.Tests;

/// <summary>Every built-in style must be complete and readable.</summary>
public class ThemePackTests
{
    private static readonly string[] IconNames =
    [
        "check", "security", "clean", "boost", "startup", "uninstall", "leftovers", "history",
        "settings", "files", "web", "hardware", "popups", "contextmenu", "services", "toolbox",
        "systemclean", "tidy", "similarimages", "duplicates", "dllpe", "hosts", "filehash", "filelock",
        "runtimes", "defenderadv", "envpath", "updates",
    ];

    private static string AppFolder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "openPCManager.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "src", "OpenPCManager.App");
    }

    [Fact]
    public void BuiltInStyles_AreTheOriginalPlusEightNewOnes()
    {
        Assert.Equal(
            ["sky-blue", "clay", "flat", "ink", "pixel", "neon", "aurora", "botanical", "riso"],
            ThemeStyleRegistry.BuiltIn.Select(t => t.Id));
    }

    [Fact]
    public void BuiltInStyles_HaveTheirBannersAndAFullIconSet()
    {
        var app = AppFolder();
        foreach (var style in ThemeStyleRegistry.BuiltIn)
        {
            var folder = style.Artwork.PackFolder;
            if (folder is { Length: > 0 } && folder != "Assets/Sky")
            {
                Assert.True(File.Exists(Path.Combine(app, folder, "day.jpg")), $"{style.Id} day banner");
                Assert.True(File.Exists(Path.Combine(app, folder, "night.jpg")), $"{style.Id} night banner");
            }

            var icons = style.Look.IconSet switch
            {
                null => Path.Combine(app, "Assets", "Icons"),
                ThemeShape.GlyphIcons => null,
                { } pack => Path.Combine(app, "Assets", "Themes", pack, "icons"),
            };
            if (icons is not null)
            {
                foreach (var name in IconNames)
                {
                    Assert.True(File.Exists(Path.Combine(icons, name + ".png")), $"{style.Id} icon {name}");
                }
            }
        }
    }

    [Fact]
    public void GlyphStyle_HasACodePointForEveryIcon() =>
        Assert.Equal(IconNames.Order(), App.Art.Glyphs.Keys.Order());

    [Fact]
    public void BuiltInStyles_KeepTextReadable()
    {
        var failures = new List<string>();
        foreach (var style in ThemeStyleRegistry.BuiltIn)
        {
            foreach (var (mode, tokens) in new[] { ("light", style.Light), ("dark", style.Dark) })
            {
                var colours = tokens.EnumeratePaletteEntries().ToDictionary(p => p.Key, p => p.Hex);
                Check("Ink", "Ground");
                Check("Ink", "Surface");
                Check("InkSoft", "Ground");
                Check("InkSoft", "Surface");
                Check("BrandInk", "Surface");
                Check("OnBrand", "Brand");
                Check("ArtButtonInk", "ArtButton");
                // The selected tab is only a solid plate in some styles; elsewhere it is a tint over the banner.
                if (colours["NavMark"].Length == 9 && colours["NavMark"].StartsWith("#FF", StringComparison.OrdinalIgnoreCase))
                {
                    Check("NavSelectedInk", "NavMark");
                }

                void Check(string text, string ground)
                {
                    var ratio = Contrast(colours[text], colours[ground]);
                    if (ratio < 4.5)
                    {
                        failures.Add($"{style.Id} {mode}: {text} on {ground} is {ratio:0.00}");
                    }
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void ExternalPackLoader_LoadsValidPackWithoutTouchingBuiltIns()
    {
        var temp = Directory.CreateTempSubdirectory("opcm-ext-theme-");
        try
        {
            var packDir = Path.Combine(temp.FullName, "custom-sample");
            Directory.CreateDirectory(packDir);
            var baseStyle = ThemeStyleRegistry.Default;
            var manifest = new ExternalThemePackManifest(
                Id: "custom-sample",
                Name: "Custom Sample",
                Description: "Test external pack",
                PreviewPrimaryHex: "#2563EB",
                PreviewSecondaryHex: "#38BDF8",
                PreviewSurfaceHex: "#F8FAFC",
                Light: baseStyle.Light,
                Dark: baseStyle.Dark);
            File.WriteAllText(
                Path.Combine(packDir, "theme.json"),
                System.Text.Json.JsonSerializer.Serialize(manifest));

            var loaded = ThemeStyleRegistry.LoadExternalPacks(temp.FullName);
            Assert.Single(loaded);
            Assert.Equal("custom-sample", loaded[0].Id);
            Assert.False(loaded[0].IsBuiltIn);
            Assert.Equal(packDir, loaded[0].Artwork.ExternalFolder);
            Assert.Equal(9, ThemeStyleRegistry.BuiltIn.Count);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static double Contrast(string first, string second)
    {
        var (a, b) = (Luminance(first), Luminance(second));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int offset)
        {
            var value = int.Parse(hex.AsSpan(hex.Length - 6 + offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }
}
