using System.Diagnostics;
using System.Text.Json;
using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Cli;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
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

    private static (MainViewModel Main, ScanSession Session, QuarantineStore Quarantine, OperationJournal Journal) NewRealMain(
        DirectoryInfo temp, IReadOnlyList<ScanRule> rules)
    {
        var folder = FolderFor(temp.FullName);
        var scope = FileCleaner.CreateScope(temp.FullName);
        var cleaner = new FileCleaner();
        var journal = cleaner.CreateOperationJournal(Path.Combine(temp.FullName, "journal"), scope);
        var quarantine = cleaner.CreateQuarantineStore(Path.Combine(temp.FullName, "quarantine"), TimeProvider.System, scope);
        var engine = new CleanupEngine(cleaner, folder, journal, quarantine, scope, TimeProvider.System);
        var session = new ScanSession((progress, cancel) =>
            new Scanner(new FileReader(), folder, TimeProvider.System)
                .Scan(rules, "tester", ScanRules.Version, cancel, progress));
        var main = new MainViewModel(
            HealthSnapshot.Sample, new AppSettings { Shell = ShellMode.Simple }, () => { }, Page.Cleanup,
            new StubSecurityReader(), new StubSystemMeter(), session,
            executeClean: (approval, progress, cancel) => engine.Execute(approval, rules, cancel, progress),
            journal: journal, quarantine: quarantine);
        return (main, session, quarantine, journal);
    }

    [Fact]
    public async Task Real_clean_through_overlay_deletes_in_test_root_and_records_in_history()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b5clean-");
        try
        {
            var tempFile = Path.Combine(temp.FullName, @"local\Temp\old.tmp");
            var dumpFile = Path.Combine(temp.FullName, @"local\CrashDumps\app.dmp");
            WriteOld(temp.FullName, @"local\Temp\old.tmp", 2 << 20);
            WriteOld(temp.FullName, @"local\CrashDumps\app.dmp", 1 << 20);
            var rules = ScanRules.Default.Where(r => r.Id is "windows.temp" or "windows.crashdumps").ToArray();
            var (main, session, quarantine, journal) = NewRealMain(temp, rules);
            try
            {
                Assert.True(main.Overlay.CanExecuteReal);
                await session.StartAsync();

                main.Workbench.Rows.Single(r => r.Candidate.Id == "windows.crashdumps").IsSelected = true;
                main.Workbench.PreviewCommand.Execute(null);

                Assert.True(main.Overlay.IsOpen && main.Overlay.IsConfirm && main.Overlay.HasQuarantineWarning);
                Assert.False(main.Overlay.IsPreview);

                await main.Overlay.ConfirmCommand.ExecuteAsync(null);

                Assert.True(main.Overlay.IsResult && main.Overlay.IsRealResult && !main.Overlay.IsCancelledResult);
                Assert.False(File.Exists(tempFile));
                Assert.False(File.Exists(dumpFile));
                Assert.Single(quarantine.List());
                Assert.Single(journal.LoadAll());
                Assert.Single(main.History.Days);
                Assert.Single(main.History.QuarantineItems);
                Assert.True(main.History.CanEmptyQuarantine);
                Assert.All(main.Overlay.Lines, l =>
                {
                    Assert.DoesNotContain("old.tmp", l.Name, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("app.dmp", l.Name, StringComparison.OrdinalIgnoreCase);
                });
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
    public async Task Without_executor_real_scan_stays_preview_only_and_deletes_nothing()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b5preview-");
        try
        {
            var tempFile = Path.Combine(temp.FullName, @"local\Temp\old.tmp");
            WriteOld(temp.FullName, @"local\Temp\old.tmp", 2 << 20);
            var rules = ScanRules.Default.Where(r => r.Id == "windows.temp").ToArray();
            var session = new ScanSession((progress, cancel) =>
                new Scanner(new FileReader(), FolderFor(temp.FullName), TimeProvider.System)
                    .Scan(rules, "tester", ScanRules.Version, cancel, progress));
            var main = NewMain(session);
            try
            {
                await session.StartAsync();
                Assert.False(main.Overlay.CanExecuteReal);

                main.Workbench.PreviewCommand.Execute(null);
                Assert.True(main.Overlay.IsPreview && !main.Overlay.IsConfirm);

                var plan = ScanPlans.Plan(session.Snapshot!, session.Chosen);
                main.Overlay.RequestReal(plan, session.Snapshot!);
                Assert.True(main.Overlay.IsPreview && !main.Overlay.IsConfirm);

                await main.Overlay.ConfirmCommand.ExecuteAsync(null);
                Assert.False(main.Overlay.IsResult);
                Assert.True(File.Exists(tempFile));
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
    public async Task Quarantine_restore_and_empty_work_through_history_and_overlay()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b5quar-");
        try
        {
            var dumpA = Path.Combine(temp.FullName, @"local\CrashDumps\a.dmp");
            var dumpB = Path.Combine(temp.FullName, @"local\CrashDumps\b.dmp");
            WriteOld(temp.FullName, @"local\CrashDumps\a.dmp", 128 * 1024);
            WriteOld(temp.FullName, @"local\CrashDumps\b.dmp", 256 * 1024);
            var rules = ScanRules.Default.Where(r => r.Id == "windows.crashdumps").ToArray();
            var (main, session, quarantine, _) = NewRealMain(temp, rules);
            try
            {
                await session.StartAsync();
                main.Workbench.Rows.Single(r => r.Candidate.Id == "windows.crashdumps").IsSelected = true;
                main.Workbench.PreviewCommand.Execute(null);
                await main.Overlay.ConfirmCommand.ExecuteAsync(null);
                main.Overlay.CloseCommand.Execute(null);

                Assert.False(File.Exists(dumpA));
                Assert.False(File.Exists(dumpB));
                Assert.Equal(2, main.History.QuarantineItems.Count);

                var entries = quarantine.List();
                var entryA = entries.Single(e => e.OriginalPath.EndsWith("a.dmp", StringComparison.OrdinalIgnoreCase));
                var rowA = main.History.QuarantineItems.Single(r => r.Id == entryA.Id);
                main.History.RestoreQuarantineCommand.Execute(rowA);
                Assert.True(main.Overlay.IsOpen && main.Overlay.IsConfirm);
                await main.Overlay.ConfirmCommand.ExecuteAsync(null);
                main.Overlay.CloseCommand.Execute(null);

                Assert.True(File.Exists(dumpA));
                Assert.Equal(Loc.Get("History_RestoreOk"), main.History.ActionMessage);
                Assert.Single(main.History.QuarantineItems);

                main.History.EmptyQuarantineCommand.Execute(null);
                Assert.True(main.Overlay.IsOpen && main.Overlay.IsConfirm);
                await main.Overlay.ConfirmCommand.ExecuteAsync(null);

                Assert.True(main.Overlay.IsResult && main.Overlay.IsRealResult);
                Assert.Empty(main.History.QuarantineItems);
                Assert.Equal(0, quarantine.TotalBytes());
                Assert.True(File.Exists(dumpA));
                Assert.False(File.Exists(dumpB));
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
    public void Every_clean_reason_has_a_localized_string()
    {
        foreach (var name in Enum.GetNames<CleanReason>())
        {
            var value = Loc.Get("CleanReason_" + name);
            Assert.False(string.IsNullOrWhiteSpace(value), $"Missing CleanReason_{name}");
            Assert.NotEqual("CleanReason_" + name, value);
        }
    }

    private static string SeedQuarantineEntry(QuarantineStore quarantine, string originalPath, byte[] payload)
    {
        var id = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
        using (var lease = quarantine.BeginEntry(id))
        {
            File.WriteAllBytes(lease.PayloadPath, payload);
            quarantine.CommitMetadata(new QuarantineEntry(
                id, Guid.NewGuid(), "windows.crashdumps", originalPath, payload.Length,
                now.UtcDateTime.AddDays(-3), hash, now, now.AddDays(30), "D:(A;;FA;;;SY)"));
        }

        return id;
    }

    [Fact]
    public async Task Empty_quarantine_only_removes_confirmed_ids_and_keeps_newly_added_items()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b5emptyids-");
        try
        {
            var rules = ScanRules.Default.Where(r => r.Id == "windows.crashdumps").ToArray();
            var (main, _, quarantine, _) = NewRealMain(temp, rules);
            try
            {
                var idA = SeedQuarantineEntry(quarantine, Path.Combine(temp.FullName, @"local\CrashDumps\a.dmp"), new byte[1024]);
                main.History.Load();
                Assert.Single(main.History.QuarantineItems);

                main.History.EmptyQuarantineCommand.Execute(null);
                Assert.True(main.Overlay.IsOpen && main.Overlay.IsConfirm);

                // Simulate another instance quarantining b.dmp after the confirm dialog opened.
                var idB = SeedQuarantineEntry(quarantine, Path.Combine(temp.FullName, @"local\CrashDumps\b.dmp"), new byte[2048]);

                await main.Overlay.ConfirmCommand.ExecuteAsync(null);

                Assert.True(main.Overlay.IsResult && main.Overlay.IsRealResult && !main.Overlay.IsFailedResult);
                var remaining = quarantine.List();
                Assert.DoesNotContain(remaining, e => e.Id == idA);
                Assert.Contains(remaining, e => e.Id == idB);
                Assert.Equal(idB, Assert.Single(main.History.QuarantineItems).Id);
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
    public void Empty_quarantine_honors_cancellation_token()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b5emptycancel-");
        try
        {
            var rules = ScanRules.Default.Where(r => r.Id == "windows.crashdumps").ToArray();
            var (main, _, quarantine, _) = NewRealMain(temp, rules);
            try
            {
                var idA = SeedQuarantineEntry(quarantine, Path.Combine(temp.FullName, @"local\CrashDumps\a.dmp"), new byte[512]);
                var idB = SeedQuarantineEntry(quarantine, Path.Combine(temp.FullName, @"local\CrashDumps\b.dmp"), new byte[1024]);
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { idA, idB };

                var result = quarantine.Empty(ids, new CancellationToken(canceled: true));

                Assert.True(result.Cancelled);
                Assert.Equal(0, result.RemovedEntries);
                Assert.Equal(2, result.RemainingEntries);
                Assert.Equal(2, quarantine.List().Count);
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
    public async Task Clean_and_empty_io_exceptions_show_failed_result_without_crashing()
    {
        var session = await Scanned();
        var plan = ScanPlans.Plan(session.Snapshot!, session.Chosen);
        var notified = 0;

        var cleanOverlay = new OverlayViewModel(
            (_, _, _) => throw new IOException("disk full"),
            () => notified++);
        cleanOverlay.RequestReal(plan, session.Snapshot!);
        await cleanOverlay.ConfirmCommand.ExecuteAsync(null);

        Assert.True(cleanOverlay.IsOpen && cleanOverlay.IsResult && cleanOverlay.IsFailedResult && !cleanOverlay.IsRunning);
        Assert.Equal(Loc.Get("Clean_IoFailed"), cleanOverlay.Warning);
        Assert.Equal(Loc.Get("Clean_FailedTitle"), cleanOverlay.ResultHeading);
        Assert.Equal(1, notified);

        var emptyOverlay = new OverlayViewModel(onRealCleanFinished: () => notified++);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Guid.NewGuid().ToString("N") };
        emptyOverlay.RequestEmptyQuarantine(ids, 1024, (_, _) => throw new UnauthorizedAccessException("denied"));
        await emptyOverlay.ConfirmCommand.ExecuteAsync(null);

        Assert.True(emptyOverlay.IsOpen && emptyOverlay.IsResult && emptyOverlay.IsFailedResult && !emptyOverlay.IsRunning);
        Assert.Equal(Loc.Get("History_EmptyFailed"), emptyOverlay.Warning);
        Assert.Equal(Loc.Get("Clean_FailedTitle"), emptyOverlay.ResultHeading);
        Assert.Equal(2, notified);
    }

    [Fact]
    public void History_read_error_does_not_claim_empty()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b5histfail-");
        var outside = Directory.CreateTempSubdirectory("openpcmanager-b5histout-");
        var link = Path.Combine(temp.FullName, "quarantine");
        try
        {
            var start = new ProcessStartInfo("cmd.exe") { CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var argument in new[] { "/c", "mklink", "/J", link, outside.FullName })
            {
                start.ArgumentList.Add(argument);
            }

            using (var process = Process.Start(start)!)
            {
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
            }

            var scope = FileCleaner.CreateScope(temp.FullName);
            var cleaner = new FileCleaner();
            var quarantine = cleaner.CreateQuarantineStore(link, TimeProvider.System, scope);
            var journal = cleaner.CreateOperationJournal(Path.Combine(temp.FullName, "journal"), scope);
            var history = new HistoryViewModel(new OverlayViewModel(), journal, quarantine);

            Assert.True(history.QuarantineLoadFailed);
            Assert.False(history.IsEmpty);
            Assert.Equal(Loc.Get("History_QuarantineLoadFailed"), history.QuarantineSummary);
            Assert.False(history.CanEmptyQuarantine);
        }
        finally
        {
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }

            temp.Delete(recursive: true);
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task History_restore_handles_locks_io_error_without_crashing()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b5restfail-");
        var outside = Directory.CreateTempSubdirectory("openpcmanager-b5restout-");
        var locksDir = Path.Combine(temp.FullName, "quarantine", ".locks");
        try
        {
            var scope = FileCleaner.CreateScope(temp.FullName);
            var cleaner = new FileCleaner();
            var quarantine = cleaner.CreateQuarantineStore(Path.Combine(temp.FullName, "quarantine"), TimeProvider.System, scope);
            var journal = cleaner.CreateOperationJournal(Path.Combine(temp.FullName, "journal"), scope);
            SeedQuarantineEntry(quarantine, Path.Combine(temp.FullName, @"local\CrashDumps\a.dmp"), [1, 2, 3, 4]);

            var overlay = new OverlayViewModel();
            var history = new HistoryViewModel(overlay, journal, quarantine);
            var row = Assert.Single(history.QuarantineItems);
            Assert.False(history.QuarantineLoadFailed);

            if (Directory.Exists(locksDir))
            {
                Directory.Delete(locksDir, recursive: true);
            }

            var start = new ProcessStartInfo("cmd.exe") { CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var argument in new[] { "/c", "mklink", "/J", locksDir, outside.FullName })
            {
                start.ArgumentList.Add(argument);
            }

            using (var process = Process.Start(start)!)
            {
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
            }

            history.RestoreQuarantineCommand.Execute(row);
            Assert.True(overlay.IsOpen && overlay.IsConfirm);
            await overlay.ConfirmCommand.ExecuteAsync(null);

            Assert.Equal(Loc.Get("History_RestoreFailed"), history.ActionMessage);
            Assert.True(history.QuarantineLoadFailed);
        }
        finally
        {
            if (Directory.Exists(locksDir))
            {
                Directory.Delete(locksDir);
            }

            temp.Delete(recursive: true);
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public void Journal_LoadAll_reports_unreadable_file_and_history_shows_error()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b5jread-");
        try
        {
            var scope = FileCleaner.CreateScope(temp.FullName);
            var journalDir = Path.Combine(temp.FullName, "journal");
            var journal = new FileCleaner().CreateOperationJournal(journalDir, scope);
            var opId = Guid.NewGuid();
            using (var writer = journal.Begin(opId, Guid.NewGuid(), "plan-1", DateTimeOffset.UtcNow, 1, ["windows.temp"], 1000))
            {
                writer.RecordFinish(DateTimeOffset.UtcNow, false, 0, 0, 1000);
            }

            var path = Path.Combine(journalDir, opId.ToString("N") + ".jsonl");
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            var ops = journal.LoadAll(out var hasUnreadable);
            Assert.Empty(ops);
            Assert.True(hasUnreadable);

            var history = new HistoryViewModel(new OverlayViewModel(), journal, null);
            Assert.True(history.HistoryLoadFailed);
            Assert.False(history.IsEmpty);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void Corrupt_quarantine_metadata_and_journal_start_report_unreadable_in_history()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-b5corrupt-");
        try
        {
            var scope = FileCleaner.CreateScope(temp.FullName);
            var cleaner = new FileCleaner();
            var quarantineDir = Path.Combine(temp.FullName, "quarantine");
            var journalDir = Path.Combine(temp.FullName, "journal");
            var quarantine = cleaner.CreateQuarantineStore(quarantineDir, TimeProvider.System, scope);
            var journal = cleaner.CreateOperationJournal(journalDir, scope);

            var qId = Guid.NewGuid().ToString("N");
            using (var lease = quarantine.BeginEntry(qId))
            {
                File.WriteAllBytes(lease.PayloadPath, [1, 2, 3, 4]);
                File.WriteAllText(Path.Combine(quarantineDir, qId, "meta.json"), "{ bad json");
            }

            Assert.Empty(quarantine.List(out var qUnreadable));
            Assert.True(qUnreadable);

            Directory.CreateDirectory(journalDir);
            File.WriteAllText(Path.Combine(journalDir, Guid.NewGuid().ToString("N") + ".jsonl"), "{\"Type\":\"finish\"}\n");
            Assert.Empty(journal.LoadAll(out var jUnreadable));
            Assert.True(jUnreadable);

            var history = new HistoryViewModel(new OverlayViewModel(), journal, quarantine);
            Assert.True(history.HistoryLoadFailed);
            Assert.True(history.QuarantineLoadFailed);
            Assert.False(history.IsEmpty);
            Assert.Equal(Loc.Get("History_QuarantineLoadFailed"), history.QuarantineSummary);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Alpha1_low_risk_mode_executes_low_risk_and_previews_review_items()
    {
        var temp = Directory.CreateTempSubdirectory("openpcmanager-alpha1vm-");
        try
        {
            var oldTemp = Path.Combine(temp.FullName, @"local\Temp\old.tmp");
            var dump = Path.Combine(temp.FullName, @"local\CrashDumps\app.dmp");
            WriteOld(temp.FullName, @"local\Temp\old.tmp", 16 * 1024);
            WriteOld(temp.FullName, @"local\CrashDumps\app.dmp", 8 * 1024);

            var folder = FolderFor(temp.FullName);
            var lowRules = RuleCatalog.All.Where(r => r.Risk == Risk.Low).ToList();
            var scope = FileCleaner.CreateScope(temp.FullName);
            var cleaner = new FileCleaner();
            var journal = cleaner.CreateOperationJournal(Path.Combine(temp.FullName, "journal"), scope);
            var quarantine = cleaner.CreateQuarantineStore(Path.Combine(temp.FullName, "quarantine"), TimeProvider.System, scope);
            var engine = new CleanupEngine(cleaner, folder, journal, quarantine, scope, TimeProvider.System, Risk.Low);
            var session = new ScanSession((progress, cancel) =>
                new Scanner(new FileReader(), folder, TimeProvider.System).Scan(RuleCatalog.All, "tester", ScanRules.Version, cancel, progress));
            var main = new MainViewModel(
                HealthSnapshot.Sample, new AppSettings { Shell = ShellMode.Simple }, () => { }, Page.Cleanup,
                new StubSecurityReader(), new StubSystemMeter(), session,
                executeClean: (approval, progress, cancel) => engine.Execute(approval, RuleCatalog.All, cancel, progress),
                journal: journal, quarantine: quarantine, maxExecutableRisk: Risk.Low, isTestRoot: false);
            try
            {
                await session.StartAsync();

                // Default selection has only low-risk items -> eligible for real confirmation.
                Assert.Equal(Loc.Format("Work_Clean", Text.Size(16 * 1024)), main.Workbench.PreviewText);
                Assert.Equal(Loc.Get("Plans_CleanConservative"), main.Plans.ConservativeButtonText);
                Assert.Equal(Loc.Get("Report_CleanupAlphaSubtitle"), main.Report.Subtitle);

                // Opting into a review item drops back to read-only preview with alpha 1 explanation.
                main.Workbench.Rows.Single(r => r.Candidate.Id == "windows.crashdumps").IsSelected = true;
                Assert.Equal(Loc.Format("Work_Preview", Text.Size(24 * 1024)), main.Workbench.PreviewText);
                main.Workbench.PreviewCommand.Execute(null);
                Assert.True(main.Overlay.IsOpen && main.Overlay.IsPreview && !main.Overlay.IsConfirm);
                Assert.Equal(Loc.Get("Preview_AlphaLowOnly"), main.Overlay.Note);
                main.Overlay.CloseCommand.Execute(null);

                // Unchecking review item restores alpha 1 real clean for low-risk only.
                main.Workbench.Rows.Single(r => r.Candidate.Id == "windows.crashdumps").IsSelected = false;
                main.Workbench.PreviewCommand.Execute(null);
                Assert.True(main.Overlay.IsOpen && main.Overlay.IsConfirm);
                Assert.Equal(Loc.Get("Confirm_RealUserNote"), main.Overlay.Note);
                await main.Overlay.ConfirmCommand.ExecuteAsync(null);
                Assert.True(main.Overlay.IsResult && main.Overlay.IsRealResult && !main.Overlay.IsFailedResult);
                Assert.False(File.Exists(oldTemp));
                Assert.True(File.Exists(dump));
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
}
