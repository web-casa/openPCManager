using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class ViewModelTests
{
    private static string[] Ticked(IEnumerable<CheckRow> rows) =>
        [.. rows.Where(r => r.IsChecked).SelectMany(r => r.Entries).Select(e => e.Id).Order()];

    // The plan page is filled from a scan; the sample catalogue stands in for one here.
    private static PlansViewModel Plans(OverlayViewModel overlay, bool offline = true)
    {
        var plans = new PlansViewModel(overlay) { RequireOffline = offline };
        plans.Load(SampleCatalog.Candidates);
        return plans;
    }

    [Fact]
    public void One_click_optimize_starts_with_nothing_that_needs_its_own_consent()
    {
        var overlay = new OverlayViewModel();
        var report = new ReportViewModel(overlay);

        Assert.Equal(["appcache", "autorun", "browser", "logs", "menu", "temp", "thumbs"], Ticked(report.Rows));

        report.ProcessCommand.Execute(null);
        Assert.Equal(7, overlay.Lines.Count);
        Assert.False(overlay.NeedsNetwork);
    }

    [Fact]
    public void Unticking_everything_asks_for_no_confirmation()
    {
        var overlay = new OverlayViewModel();
        var report = new ReportViewModel(overlay);
        foreach (var row in report.Rows)
        {
            row.IsChecked = false;
        }

        report.ProcessCommand.Execute(null);

        Assert.False(overlay.IsOpen);
    }

    [Fact]
    public void Previewing_the_result_screen_approves_nothing()
    {
        var overlay = new OverlayViewModel();
        overlay.Request(Planner.Build(SampleCatalog.Candidates));

        overlay.PreviewResult(Planner.Build(SampleCatalog.Candidates));
        var shown = overlay.Summary;
        overlay.ConfirmCommand.Execute(null);

        Assert.True(overlay.IsResult);
        Assert.Equal(shown, overlay.Summary);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-10")]
    [InlineData("0")]
    public void An_invalid_goal_cannot_be_approved(string text)
    {
        var plans = Plans(new OverlayViewModel(), offline: false);
        plans.ReviewRows[0].IsChecked = true;

        plans.TargetText = text;

        Assert.True(plans.IsTargetInvalid);
        Assert.Equal(0, plans.ConservativeProgress);
        Assert.False(plans.ApproveConservativeCommand.CanExecute(null));
        Assert.False(plans.ApproveBalancedCommand.CanExecute(null));
    }

    [Fact]
    public void A_new_request_forgets_earlier_ticks()
    {
        var plans = Plans(new OverlayViewModel(), offline: false);
        plans.ReviewRows[0].IsChecked = true;

        plans.Request(10);

        Assert.True(plans.RequireOffline);
        Assert.Empty(Ticked(plans.ReviewRows));
        Assert.Equal(10, plans.Target);
    }

    [Fact]
    public void Each_plan_shows_its_own_id_and_the_confirmation_repeats_it()
    {
        var overlay = new OverlayViewModel();
        var plans = Plans(overlay, offline: false);
        plans.ReviewRows[0].IsChecked = true;
        Assert.NotEqual(plans.ConservativeId, plans.BalancedId);

        plans.ApproveConservativeCommand.Execute(null);

        Assert.Equal(plans.ConservativeId, overlay.PlanId);
    }

    [Fact]
    public void Wizard_walks_to_the_end_and_resets()
    {
        var wizard = new WizardViewModel();
        wizard.StartCommand.Execute(null);
        wizard.CleanCommand.Execute(null);
        Assert.False(wizard.DisableCommand.CanExecute(null));
        wizard.StartupRows[0].IsChecked = true;

        wizard.DisableCommand.Execute(null);
        Assert.True(wizard.IsDone);

        wizard.Restart();
        Assert.True(wizard.IsCheck);
        Assert.Empty(Ticked(wizard.StartupRows));
    }

    [Fact]
    public void A_space_phrase_offers_one_way_into_the_plan_comparison()
    {
        double? asked = null;
        var palette = new PaletteViewModel(_ => { }, gb => asked = gb);
        palette.OpenCommand.Execute(null);

        palette.Query = "释放 ２０ GB";
        palette.RunCommand.Execute(null);

        Assert.Equal(20, asked);
    }

    [Fact]
    public void Every_key_built_from_data_has_a_text()
    {
        var keys = SampleCatalog.Candidates.Select(c => c.Id).Concat(OpenPCManager.Windows.RuleCatalog.All.Select(r => r.Id))
            .SelectMany(id => new[] { "Item_" + id, "Impact_" + id })
            .Concat(SampleCatalog.Leftovers.Select(e => "Leftover_" + e.Id))
            .Concat(SampleLists.Startup.Select(s => "App_" + s.Id))
            .Concat(SampleLists.Apps.Select(a => "App_" + a.Id))
            .Concat(SampleLists.BackgroundApps.Select(a => "App_" + a.Id))
            .Concat(SampleLists.History.Select(h => "History_" + h.Id))
            .Concat(Enum.GetNames<StartupImpact>().Select(i => "StartupImpact_" + i))
            .Concat(Enum.GetNames<StartupSource>().Select(s => "StartupSource_" + s))
            .Concat(Enum.GetNames<Weather>().Select(w => "Weather_" + w))
            .Concat(Enum.GetNames<Page>().Select(p => "Title_" + p))
            .Concat(Enum.GetNames<Risk>().SelectMany(r => new[] { "Risk_" + r, "Group_" + r }));

        Assert.All(keys, key => Assert.NotEqual(key, Loc.Get(key)));
    }
}
