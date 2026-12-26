using System.Windows.Media;
using OpenPCManager.App;
using OpenPCManager.App.Controls;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class DesignTests
{
    [Theory]
    [InlineData(100, Weather.Clear)]
    [InlineData(90, Weather.Clear)]
    [InlineData(89, Weather.Fair)]
    [InlineData(60, Weather.Fair)]
    [InlineData(59, Weather.Overcast)]
    [InlineData(0, Weather.Overcast)]
    public void The_score_decides_the_weather(int score, Weather expected) =>
        Assert.Equal(expected, HealthSnapshot.WeatherFor(score));

    [Theory]
    [InlineData(100, 5, 1)]
    [InlineData(500, 5, 2)]
    [InlineData(730, 5, 3)]
    [InlineData(5000, 5, 5)]
    public void Tiles_use_as_many_columns_as_fit(double width, int count, int expected) =>
        Assert.Equal(expected, TilePanel.ColumnsFor(width, 236, 10, count));

    // WCAG AA: 4.5:1 for text, in both themes.
    [Theory]
    [InlineData("Ink", "Ground")]
    [InlineData("Ink", "Surface")]
    [InlineData("InkSoft", "Ground")]
    [InlineData("InkSoft", "Surface")]
    [InlineData("InkSoft", "Raised")]
    [InlineData("InkSoft", "Free")]
    [InlineData("BrandInk", "Ground")]
    [InlineData("BrandInk", "Surface")]
    [InlineData("BrandInk", "BrandSoft")]
    [InlineData("GoodInk", "GoodSoft")]
    [InlineData("WarnInk", "WarnSoft")]
    [InlineData("WarnInk", "Surface")]
    [InlineData("DangerInk", "DangerSoft")]
    public void Text_colours_are_readable(string text, string ground)
    {
        foreach (var dark in new[] { false, true })
        {
            Assert.True(Contrast(Palette.Get(text, dark), Palette.Get(ground, dark)) >= 4.5, $"{text} on {ground}, dark: {dark}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void White_is_readable_on_the_brand_colour(bool dark) =>
        Assert.True(Contrast(Colors.White, Palette.Brand(dark)) >= 4.5);

    // WCAG: 3:1 for icons and other signs that carry meaning.
    [Theory]
    [InlineData("Good")]
    [InlineData("Warn")]
    [InlineData("Danger")]
    [InlineData("Clean")]
    public void State_colours_stand_out_from_the_card(string key)
    {
        foreach (var dark in new[] { false, true })
        {
            Assert.True(Contrast(Palette.Get(key, dark), Palette.Get("Surface", dark)) >= 3, $"{key}, dark: {dark}");
        }
    }

    [Fact]
    public void Nothing_is_ticked_for_the_user_on_the_speed_and_startup_pages()
    {
        var overlay = new OverlayViewModel();
        var boost = new BoostViewModel(overlay);
        var startup = new StartupViewModel(overlay);

        Assert.DoesNotContain(boost.Rows, r => r.IsChecked);
        Assert.DoesNotContain(startup.Suggested.Concat(startup.Keep), r => r.IsChecked);
        Assert.False(boost.ApplyCommand.CanExecute(null));
        Assert.False(startup.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public void Only_leftovers_with_a_backup_start_ticked()
    {
        var leftovers = new LeftoversViewModel(new OverlayViewModel());

        Assert.All(leftovers.Rows, r => Assert.Equal(!r.NeedsElevation, r.IsChecked));
        Assert.Contains(leftovers.Rows, r => r.IsChecked);
        Assert.Contains(leftovers.Rows, r => !r.IsChecked);
    }

    [Fact]
    public void The_new_pages_only_ask_and_never_act_on_their_own()
    {
        var overlay = new OverlayViewModel();
        var boost = new BoostViewModel(overlay);
        boost.Rows[0].IsChecked = true;
        boost.ApplyCommand.Execute(null);
        Assert.True(overlay.IsOpen && overlay.IsConfirm);
        overlay.CloseCommand.Execute(null);

        var uninstall = new UninstallViewModel(overlay);
        uninstall.UninstallCommand.Execute(uninstall.Rows[0]);
        Assert.True(overlay.IsOpen && overlay.IsConfirm);
        overlay.CloseCommand.Execute(null);

        var history = new HistoryViewModel(overlay);
        history.RestoreCommand.Execute(history.Days.SelectMany(d => d).First(r => r.CanRestore));
        Assert.True(overlay.IsOpen && overlay.IsConfirm);
    }

    // A screen reader must get new rows after a search, not the nodes of removed ones.
    [Fact]
    public void Searching_apps_gives_new_rows_that_only_match()
    {
        var uninstall = new UninstallViewModel(new OverlayViewModel());
        var name = uninstall.Rows[1].Name;

        uninstall.Search = name;
        var first = Assert.Single(uninstall.Shown);
        uninstall.Search = name + " ";
        var second = Assert.Single(uninstall.Shown);

        Assert.NotSame(first, second);
        Assert.NotEqual(first, second);
        uninstall.Search = "no such app";
        Assert.True(uninstall.IsEmpty);
    }

    [Fact]
    public void The_app_count_follows_the_search()
    {
        var uninstall = new UninstallViewModel(new OverlayViewModel());
        var all = uninstall.CountText;

        uninstall.Search = "no such app";
        Assert.Equal(Loc.Format("Uninstall_Matches", 0, uninstall.Rows.Count), uninstall.CountText);
        Assert.False(uninstall.HasMatches);
        uninstall.Search = "";
        Assert.Equal(all, uninstall.CountText);
    }

    // 1920×1080 at 200% leaves about 960×516, shorter than the design minimum.
    [Theory]
    [InlineData(1100, 760, 900, 600, 960, 516, 960, 516, 900, 516)]
    [InlineData(1100, 760, 900, 600, 1920, 1040, 1100, 760, 900, 600)]
    [InlineData(600, 400, 900, 600, 1920, 1040, 900, 600, 900, 600)]
    [InlineData(940, 640, 820, 580, 780, 560, 780, 560, 780, 560)]
    public void A_window_never_opens_larger_than_the_desktop(
        double width, double height, double minWidth, double minHeight, double areaWidth, double areaHeight,
        double fitWidth, double fitHeight, double floorWidth, double floorHeight)
    {
        var (size, minimum) = WindowFit.Fit(new(width, height), new(minWidth, minHeight), new(areaWidth, areaHeight));

        Assert.Equal((fitWidth, fitHeight), (size.Width, size.Height));
        Assert.Equal((floorWidth, floorHeight), (minimum.Width, minimum.Height));
    }

    [Theory]
    [InlineData(-200, 600, 0)]
    [InlineData(900, 600, 440)]
    [InlineData(100, 600, 100)]
    public void A_window_stays_on_the_screens(double wanted, double length, double expected) =>
        Assert.Equal(expected, WindowFit.Position(wanted, length, 0, 1040));

    // A tint cannot be seen in high contrast, so the selection gets an outline there and only there.
    [Fact]
    public void High_contrast_shows_the_selection_and_keeps_brand_text_readable()
    {
        var normal = new System.Windows.ResourceDictionary();
        var contrast = new System.Windows.ResourceDictionary();
        Palette.Apply(normal, false, highContrast: false);
        Palette.Apply(contrast, false, highContrast: true);

        static Color Of(System.Windows.ResourceDictionary d, string key) => ((SolidColorBrush)d[key + "Brush"]).Color;
        Assert.Equal(0, Of(normal, "SelectedLine").A);
        Assert.Equal(System.Windows.SystemColors.HighlightColor, Of(contrast, "SelectedLine"));
        Assert.Equal(System.Windows.SystemColors.HighlightTextColor, Of(contrast, "OnBrand"));
    }

    [Fact]
    public void A_plan_without_sizes_does_not_claim_zero_gigabytes()
    {
        var overlay = new OverlayViewModel();
        overlay.Request(new OperationPlan([new PlanEntry("games", ActionKind.Uninstall)]));

        Assert.DoesNotContain("GB", overlay.Summary);
        overlay.ConfirmCommand.Execute(null);
        Assert.DoesNotContain("GB", overlay.Summary);
    }

    [Fact]
    public void The_sky_clears_only_after_the_work_is_done()
    {
        var overlay = new OverlayViewModel();
        overlay.Request(Planner.Build(SampleCatalog.Candidates));
        Assert.NotEqual(Weather.Clear, overlay.Weather);

        overlay.ConfirmCommand.Execute(null);

        Assert.Equal(Weather.Clear, overlay.Weather);
    }

    [Fact]
    public void Skipping_every_wizard_step_says_so()
    {
        var wizard = new WizardViewModel();
        wizard.StartCommand.Execute(null);
        wizard.SkipCleanCommand.Execute(null);
        wizard.SkipStartupCommand.Execute(null);

        Assert.Equal(Loc.Get("Wizard_DoneNothing"), wizard.DoneText);
    }

    private static double Contrast(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Linear(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }
}