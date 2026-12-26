using System.Diagnostics;
using System.Text.Json;
using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Cli;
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

    private static Func<string, string?> FolderFor(string root) => token => token.ToUpperInvariant() switch
    {
        "%LOCALAPPDATA%" => Path.Combine(root, "local"),
        "%APPDATA%" => Path.Combine(root, "roaming"),
        "%USERPROFILE%" => Path.Combine(root, "profile"),
        _ => null,
    };

    private static MainViewModel NewMain(ScanSession session, Func<string, PlanFileResult>? openPlan = null) =>
        new(HealthSnapshot.Sample, new AppSettings { Shell = ShellMode.Simple }, () => { }, Page.Home,
            new StubSecurityReader(), new StubSystemMeter(), session, openPlan);

    private static void WriteOld(string root, string relative, int bytes, int ageDays = 3)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-ageDays));
    }

    private static void HardLink(string link, string target)
    {
        var start = new ProcessStartInfo("cmd.exe") { CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "/c", "mklink", "/H", link, target })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task Empty_scan_keeps_every_page_working()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-empty-");
        try
        {
            var folder = FolderFor(temp.FullName);
            var session = new ScanSession((progress, cancel) =>
                new Scanner(new FileReader(), folder, TimeProvider.System)
                    .Scan(RuleCatalog.All, "tester", ScanRules.Version, cancel, progress));
            var main = NewMain(session);
            try
            {
                await session.StartAsync();

                Assert.Equal(ScanStatus.Complete, session.Snapshot!.Status);
                Assert.Empty(session.Snapshot.Candidates);
                Assert.True(main.Scan.IsNothing);
                Assert.True(main.Scan.ShowState);
                Assert.False(main.Scan.HasResult);
                Assert.False(main.Scan.HasWarning);
                Assert.Equal(Loc.Get("Scan_Nothing"), main.Scan.Title);
                Assert.Empty(main.Workbench.Rows);
                Assert.False(main.Workbench.PreviewCommand.CanExecute(null));
                main.Report.CleanupOnly = true;
                Assert.True(main.ShowReportState);
                Assert.Empty(main.Report.Rows);
                Assert.Empty(main.Plans.ConservativeLines);
                Assert.Empty(main.Plans.ReviewRows);
                Assert.False(main.Plans.ApproveConservativeCommand.CanExecute(null));
                Assert.False(main.Plans.ApproveBalancedCommand.CanExecute(null));
                main.Palette.Query = "free 20 GB";
                Assert.Equal(Loc.Get("Palette_PlansNeedScan"), Assert.Single(main.Palette.Items).Note);
                foreach (var page in Enum.GetValues<Page>())
                {
                    main.NavigateCommand.Execute(page);
                }
            }
            finally
            {
                main.Detach();
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Scan_without_browsers_shows_other_findings_cleanly()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-nobrowser-");
        try
        {
            WriteOld(temp.FullName, @"local\Temp\old.tmp", 2 << 20);
            var folder = FolderFor(temp.FullName);
            var session = new ScanSession((progress, cancel) =>
                new Scanner(new FileReader(), folder, TimeProvider.System)
                    .Scan(RuleCatalog.All, "tester", ScanRules.Version, cancel, progress));
            var main = NewMain(session);
            try
            {
                await session.StartAsync();

                Assert.Equal(ScanStatus.Complete, session.Snapshot!.Status);
                var candidate = Assert.Single(session.Snapshot.Candidates);
                Assert.Equal("windows.temp", candidate.Rule.Id);
                Assert.DoesNotContain(session.Snapshot.Candidates, c => c.Rule.Id.StartsWith("browser.", StringComparison.Ordinal));
                Assert.True(main.Scan.HasResult);
                Assert.False(main.Scan.ShowState);
                Assert.Equal("windows.temp", Assert.Single(main.Workbench.Rows).Candidate.Id);
                Assert.True(main.Workbench.PreviewCommand.CanExecute(null));
                main.Workbench.PreviewCommand.Execute(null);
                Assert.True(main.Overlay.IsPreview && !main.Overlay.IsConfirm);
                main.Report.CleanupOnly = true;
                Assert.True(main.ShowReportList);
                var row = Assert.Single(main.Report.Rows);
                Assert.True(row.IsChecked);
                Assert.Equal("windows.temp", row.Entries[0].Id);
                Assert.Single(main.Plans.ConservativeLines);
                Assert.True(main.Plans.ApproveConservativeCommand.CanExecute(null));
            }
            finally
            {
                main.Detach();
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task All_access_denied_marks_scan_incomplete_and_keeps_every_page_working()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-denied-");
        try
        {
            var folder = FolderFor(temp.FullName);
            var session = new ScanSession((progress, cancel) =>
                new Scanner(new DeniedReader(), folder, TimeProvider.System)
                    .Scan(RuleCatalog.All, "tester", ScanRules.Version, cancel, progress));
            var main = NewMain(session);
            try
            {
                await session.StartAsync();

                Assert.Equal(ScanStatus.Partial, session.Snapshot!.Status);
                Assert.Empty(session.Snapshot.Candidates);
                Assert.NotEmpty(session.Snapshot.Skipped);
                Assert.All(session.Snapshot.Skipped, s => Assert.Equal(SkipReason.AccessDenied, s.Reason));
                Assert.False(main.Scan.HasResult);
                Assert.True(main.Scan.ShowState);
                Assert.True(main.Scan.HasWarning);
                Assert.Equal(Loc.Get("Scan_Incomplete"), main.Scan.Title);
                Assert.Equal(Loc.Get("Scan_Partial"), main.Scan.Message);
                main.Report.CleanupOnly = true;
                Assert.True(main.ShowReportState);
                Assert.Empty(main.Report.Rows);
                Assert.Empty(main.Workbench.Rows);
                Assert.False(main.Workbench.PreviewCommand.CanExecute(null));
                Assert.False(main.Plans.ApproveConservativeCommand.CanExecute(null));
                Assert.False(main.Plans.ApproveBalancedCommand.CanExecute(null));
                foreach (var page in Enum.GetValues<Page>())
                {
                    main.NavigateCommand.Execute(page);
                }
            }
            finally
            {
                main.Detach();
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Cli_and_ui_agree_on_the_same_snapshot()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-agree-");
        try
        {
            var primary = Path.Combine(temp.FullName, @"local\Temp\a.tmp");
            WriteOld(temp.FullName, @"local\Temp\a.tmp", 2 << 20);
            HardLink(Path.Combine(temp.FullName, @"local\Temp\a-link.tmp"), primary);
            var shared = Path.Combine(temp.FullName, @"local\Temp\shared.tmp");
            WriteOld(temp.FullName, @"local\Temp\shared.tmp", 1 << 20);
            HardLink(Path.Combine(temp.FullName, "keeper.tmp"), shared);
            WriteOld(temp.FullName, @"local\npm-cache\_cacache\pkg.tgz", 3 << 20);

            var folder = FolderFor(temp.FullName);
            var rules = ScanRules.Default.Where(r => r.Id is "windows.temp" or "dev.npm.cache").ToArray();
            var store = new SnapshotStore(Path.Combine(temp.FullName, "scans"), TimeProvider.System, folder);
            var scanner = new Scanner(new FileReader(), folder, TimeProvider.System);
            var output = new StringWriter();
            var runner = new CliRunner(scanner, store, rules, "tester", "tester", output, TextWriter.Null);

            Assert.Equal(CliRunner.Ok, runner.Run(["scan"], TestContext.Current.CancellationToken));
            var scanText = output.ToString();
            using var scanDoc = JsonDocument.Parse(scanText);
            var scanJson = scanDoc.RootElement;
            var scanId = Guid.Parse(scanJson.GetProperty("scanId").GetString()!);

            output.GetStringBuilder().Clear();
            Assert.Equal(CliRunner.Ok, runner.Run(["plan", "--scan-id", scanId.ToString()], TestContext.Current.CancellationToken));
            var planText = output.ToString();
            var planPath = Path.Combine(temp.FullName, "plan.json");
            File.WriteAllText(planPath, planText);
            using var planDoc = JsonDocument.Parse(planText);
            var expectedBytes = planDoc.RootElement.GetProperty("expectedBytes").GetInt64();
            var expectedCount = planDoc.RootElement.GetProperty("candidateIds").GetArrayLength();

            var loaded = store.LoadFor(scanId, "tester", rules)!;
            var session = new ScanSession((_, _) => loaded);
            var main = NewMain(session, path => PlanFile.Open(path, store, rules, "tester"));
            try
            {
                await session.StartAsync();

                Assert.Equal(scanJson.GetProperty("bytes").GetInt64(), session.Snapshot!.Bytes);
                Assert.Equal(scanJson.GetProperty("reclaimableBytes").GetInt64(), session.Snapshot.ReclaimableBytes);

                var cliCandidates = scanJson.GetProperty("candidates").EnumerateArray().ToList();
                Assert.Equal(cliCandidates.Count, main.Workbench.Rows.Count);
                main.Report.CleanupOnly = true;
                Assert.Equal(cliCandidates.Count, main.Report.Rows.Count);
                foreach (var cli in cliCandidates)
                {
                    var ruleId = cli.GetProperty("ruleId").GetString()!;
                    var reclaimable = cli.GetProperty("reclaimableBytes").GetInt64();
                    Assert.Equal(reclaimable, session.Snapshot.Candidates.Single(c => c.Rule.Id == ruleId).ReclaimableBytes);
                    Assert.Equal(OpenPCManager.App.ViewModels.Text.Size(reclaimable), main.Workbench.Rows.Single(r => r.Candidate.Id == ruleId).SizeText);
                    Assert.Equal(OpenPCManager.App.ViewModels.Text.Size(reclaimable), main.Report.Rows.Single(r => r.Entries[0].Id == ruleId).SizeText);
                }

                var expectedSize = OpenPCManager.App.ViewModels.Text.Size(expectedBytes);
                Assert.Equal(expectedSize, main.Plans.ConservativeTotal);
                Assert.Equal(Loc.Format("Work_Preview", expectedSize), main.Workbench.PreviewText);
                Assert.Equal(Loc.Format("Report_Total", expectedSize), main.Report.TotalText);

                await main.Plans.OpenFileAsync(planPath);
                Assert.True(main.Overlay.IsPreview && !main.Overlay.IsConfirm);
                Assert.Equal(Loc.Format("Confirm_Summary", expectedCount, expectedSize), main.Overlay.Summary);
            }
            finally
            {
                main.Detach();
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private sealed class StubSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class StubSystemMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(0, 1, 2, 1, 2, 0, 0);
    }

    private sealed class DeniedReader : IFileReader
    {
        public RootState Probe(string directory) => RootState.AccessDenied;
        public IReadOnlyList<DirectoryEntry> List(string directory) => [];
        public FileFacts Identify(string file) => throw new UnauthorizedAccessException();
    }

    [Fact]
    public void Zero_reclaimable_real_candidate_uses_real_size_units_in_plans()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-zero-");
        try
        {
            var lowFile = Path.Combine(temp.FullName, @"local\Temp\shared.tmp");
            WriteOld(temp.FullName, @"local\Temp\shared.tmp", 1 << 20);
            HardLink(Path.Combine(temp.FullName, "keeper.tmp"), lowFile);
            var reviewFile = Path.Combine(temp.FullName, @"local\npm-cache\_cacache\shared.tgz");
            WriteOld(temp.FullName, @"local\npm-cache\_cacache\shared.tgz", 2 << 20);
            HardLink(Path.Combine(temp.FullName, "keeper2.tgz"), reviewFile);

            var rules = ScanRules.Default.Where(r => r.Id is "windows.temp" or "dev.npm.cache").ToArray();
            var snapshot = new Scanner(new FileReader(), FolderFor(temp.FullName), TimeProvider.System)
                .Scan(rules, "tester", ScanRules.Version, TestContext.Current.CancellationToken);
            var plans = new PlansViewModel(new OverlayViewModel());
            plans.Load(snapshot);

            var zero = OpenPCManager.App.ViewModels.Text.Size(0);
            Assert.Equal(zero, Assert.Single(plans.ConservativeLines).SizeText);
            Assert.Equal(zero, Assert.Single(plans.ReviewRows).SizeText);
            Assert.DoesNotContain("GB", Assert.Single(plans.ConservativeLines).SizeText);
            Assert.DoesNotContain("GB", Assert.Single(plans.ReviewRows).SizeText);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Palette_counts_cross_candidate_hard_links_like_plans()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-palette-");
        try
        {
            var first = Path.Combine(temp.FullName, @"local\Temp\shared.bin");
            WriteOld(temp.FullName, @"local\Temp\shared.bin", 2 << 20);
            var edgeCache = Path.Combine(temp.FullName, @"local\Microsoft\Edge\User Data\Default\Cache");
            Directory.CreateDirectory(edgeCache);
            HardLink(Path.Combine(edgeCache, "shared.bin"), first);

            var rules = ScanRules.Default.Where(r => r.Id is "windows.temp" or "browser.edge.cache").ToArray();
            var session = new ScanSession((progress, cancel) =>
                new Scanner(new FileReader(), FolderFor(temp.FullName), TimeProvider.System)
                    .Scan(rules, "tester", ScanRules.Version, cancel, progress));
            var main = NewMain(session);
            try
            {
                await session.StartAsync();
                main.Palette.Query = "free 20 GB";

                var expected = OpenPCManager.App.ViewModels.Text.Size(2 << 20);
                Assert.Equal(expected, main.Plans.ConservativeTotal);
                Assert.Equal(Loc.Format("Palette_PlansNote", expected, expected), Assert.Single(main.Palette.Items).Note);
            }
            finally
            {
                main.Detach();
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Report_process_command_is_disabled_when_nothing_is_ticked()
    {
        var sample = new ReportViewModel(new OverlayViewModel());
        Assert.True(sample.ProcessCommand.CanExecute(null));
        foreach (var row in sample.Rows)
        {
            row.IsChecked = false;
        }

        Assert.False(sample.ProcessCommand.CanExecute(null));
        sample.Rows[0].IsChecked = true;
        Assert.True(sample.ProcessCommand.CanExecute(null));

        var session = await Scanned();
        var real = new ReportViewModel(new OverlayViewModel(), session) { CleanupOnly = true };
        Assert.True(real.ProcessCommand.CanExecute(null));
        foreach (var row in real.Rows)
        {
            row.IsChecked = false;
        }

        Assert.False(real.ProcessCommand.CanExecute(null));
        real.Rows[0].IsChecked = true;
        Assert.True(real.ProcessCommand.CanExecute(null));
    }
}
