using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

/// <summary>The scan as the windows use it. Files are made under the temp directory.</summary>
public sealed class ScanViewTests : IDisposable
{
    private static readonly ScanRule[] Rules =
    [
        new("windows.temp", Risk.Low, false, @"%Home%\temp"),
        new("dev.npm.cache", Risk.Review, true, @"%Home%\npm"),
    ];

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-view-");

    public ScanViewTests()
    {
        Write(@"temp\a.tmp", 3 << 20);
        Write(@"npm\b.tgz", 5 << 20);
    }

    public void Dispose() => _root.Delete(recursive: true);

    private void Write(string relative, int bytes)
    {
        var path = Path.Combine(_root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    private ScanSession Session() => new((progress, cancel) =>
        new Scanner(new FileReader(), t => t == "%Home%" ? _root.FullName : null, TimeProvider.System)
            .Scan(Rules, "tester", "test", cancel, progress));

    private async Task<ScanSession> Scanned()
    {
        var session = Session();
        await session.StartAsync();
        return session;
    }

    [Fact]
    public async Task A_finished_scan_ticks_the_low_risk_findings_only()
    {
        var session = await Scanned();

        Assert.Equal(ScanPhase.Done, session.Phase);
        Assert.Equal(["windows.temp"], session.Chosen);
    }

    [Fact]
    public async Task A_cancelled_scan_is_shown_as_incomplete()
    {
        var session = new ScanSession((progress, _) =>
            new Scanner(new FileReader(), t => t == "%Home%" ? _root.FullName : null, TimeProvider.System)
                .Scan(Rules, "tester", "test", new CancellationToken(canceled: true), progress));
        var view = new ScanViewModel(session);

        await session.StartAsync();

        Assert.False(view.HasResult);
        Assert.Equal(Loc.Get("Scan_Cancelled"), view.Message);
    }

    [Fact]
    public async Task A_scan_that_fails_says_so_instead_of_crashing()
    {
        var session = new ScanSession((_, _) => throw new InvalidOperationException("boom"));

        await session.StartAsync();

        Assert.Equal(ScanPhase.Failed, session.Phase);
        Assert.Null(session.Snapshot);
    }

    [Fact]
    public async Task Real_findings_can_be_previewed_but_never_approved()
    {
        var session = await Scanned();
        var overlay = new OverlayViewModel();
        var workbench = new WorkbenchViewModel(overlay, session);

        workbench.PreviewCommand.Execute(null);

        Assert.True(overlay.IsOpen && overlay.IsPreview && overlay.CanClose);
        Assert.False(overlay.IsConfirm);
        Assert.Equal(Loc.Format("Confirm_Summary", 1, "3 MB"), overlay.Summary);
        overlay.ConfirmCommand.Execute(null);
        Assert.False(overlay.IsResult);
    }

    [Fact]
    public async Task Ticks_are_shared_by_both_interfaces()
    {
        var session = await Scanned();
        var overlay = new OverlayViewModel();
        var workbench = new WorkbenchViewModel(overlay, session);

        workbench.Rows.Single(r => r.Candidate.Id == "dev.npm.cache").IsSelected = true;
        var report = new ReportViewModel(overlay, session) { CleanupOnly = true };

        Assert.All(report.Rows, r => Assert.True(r.IsChecked));
        report.Rows[0].IsChecked = false;
        Assert.Single(session.Chosen);
        report.ProcessCommand.Execute(null);
        Assert.True(overlay.IsPreview);
    }

    [Fact]
    public async Task A_plan_belongs_to_one_scan_and_keeps_that_through_approval()
    {
        var session = await Scanned();
        var first = ScanPlans.Plan(session.Snapshot!, session.Chosen);
        await session.StartAsync();
        var second = ScanPlans.Plan(session.Snapshot!, session.Chosen);

        Assert.Equal(3 << 20, first.ExactBytes);
        Assert.NotEqual(first.Id, second.Id);
        var gate = new ApprovalGate();
        gate.Propose(first);
        Assert.Equal(first.Id, gate.Approve()!.Id);
    }

    // 19.96 GB rounds to 20.0 on screen, but it is still short of a 20 GB goal.
    [Fact]
    public void A_goal_is_not_reached_by_rounding()
    {
        var plan = new OperationPlan([]) { ExactBytes = (long)(19.96 * OperationPlan.BytesPerGb) };

        Assert.Equal(20, plan.TotalGb);
        Assert.True(plan.ShortfallGb(20) > 0);
    }

    [Fact]
    public async Task A_second_scan_starts_from_the_low_risk_findings_again()
    {
        var session = await Scanned();
        var report = new ReportViewModel(new OverlayViewModel(), session) { CleanupOnly = true };
        // Untick the low-risk one and tick the one to review.
        foreach (var row in report.Rows)
        {
            row.IsChecked = !row.IsChecked;
        }

        Assert.Equal(["dev.npm.cache"], session.Chosen);

        await session.StartAsync();
        report.Load();

        Assert.Equal(["windows.temp"], session.Chosen);
        Assert.Equal(["windows.temp"], report.Rows.Where(r => r.IsChecked).Select(r => r.Entries[0].Id));
    }

    [Fact]
    public async Task A_scan_that_was_not_stored_offers_no_command_line()
    {
        var stored = await Scanned();
        var session = new ScanSession((_, _) => stored.Snapshot! with { Unsaved = true });
        await session.StartAsync();

        var workbench = new WorkbenchViewModel(new OverlayViewModel(), session);

        Assert.All(workbench.Rows, r => Assert.DoesNotContain("pcctl", r.Command));
    }

    [Theory]
    [InlineData(0L, "0 KB")]
    [InlineData(1L, "1 KB")]
    [InlineData((1L << 20) - 1, "1 MB")]
    [InlineData((1L << 30) - 1, "1 GB")]
    [InlineData(5L << 20, "5 MB")]
    [InlineData(3L << 29, "1.5 GB")]
    public void Real_sizes_use_the_unit_that_suits_them(long bytes, string expected) =>
        // The decimal separator follows the user's region.
        Assert.Equal(expected.Replace(".", System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator),
            OpenPCManager.App.ViewModels.Text.Size(bytes));
}
