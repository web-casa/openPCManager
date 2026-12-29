using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Xml.Linq;
using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Uninstall;
using Xunit;

namespace OpenPCManager.Tests;

/// <summary>
/// Stage 6 (v0.1 Beta) tests: real health score wiring, deferred security hardening fixes
/// (admin-trusted startup backup, ApprovalGate cross-kind maxRisk, CleanScope internal store guard,
/// OverlayViewModel execution-vs-expired exception separation, ViewModel Load() error boundaries),
/// 4-language .resx key &amp; placeholder parity, and High Contrast palette completeness.
/// </summary>
public sealed partial class Stage6BetaTests
{
    [GeneratedRegex(@"\{[0-9]+(?::[^}]+)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    private sealed class StubSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new()
        {
            Antivirus = [new("Windows Defender", AntivirusState.On, true)],
            Defender = new DefenderFacts { Active = true, RealTime = true, Pua = ProtectionMode.On },
        };
    }

    private sealed class StubSystemMeter(long diskUsed, long diskTotal) : ISystemMeter
    {
        public ResourceSample Sample() => new(0, 1, 2, diskUsed, diskTotal, 0, 0);
    }

    private sealed class ThrowingProcessReader : IProcessReader
    {
        public IReadOnlyList<ProcessInstance> ListCurrentUserProcesses() => throw new IOException("Boom");
    }

    private sealed class ThrowingStartupReader : IStartupReader
    {
        public IReadOnlyList<StartupEntry> ListAll() => throw new UnauthorizedAccessException("Denied");
    }

    private sealed class ThrowingAppReader : IInstalledAppReader
    {
        public IReadOnlyList<InstalledSoftware> ListAll() => throw new IOException("Registry error");
    }

    private sealed class ThrowingLeftoverReader : ILeftoverReader
    {
        public IReadOnlyList<LeftoverItem> ListAll() => throw new UnauthorizedAccessException("Locked");
    }

    [Fact]
    public void HealthSnapshot_FromLiveData_Computes_Accurate_Deductions_And_Clamps()
    {
        var now = DateTimeOffset.UtcNow;

        // Perfect machine: 100 score, Clear weather, no issues
        var perfect = HealthSnapshot.FromLiveData(500, 300, 0.2, 0.1, 2, 0, 20, 0, 3, 0.8, now);
        Assert.Equal(100, perfect.Score);
        Assert.Equal(Weather.Clear, perfect.Weather);
        Assert.Empty(perfect.Issues);
        Assert.Equal(now, perfect.CheckedAt);

        // Mild warnings: cleanable >= 1 GB (-5), 2 startup suggested (-4), 1 leftover (-3) => 88 Fair
        var fair = HealthSnapshot.FromLiveData(256, 40, 2.0, 0.5, 5, 2, 30, 1, 4, 1.2, now);
        Assert.Equal(88, fair.Score);
        Assert.Equal(Weather.Fair, fair.Weather);
        Assert.Equal(3, fair.Issues.Count);

        // Severe: free < 15 GB (-10), 10 startup suggested (capped -10), 5 leftovers (capped -10) => 70
        var low = HealthSnapshot.FromLiveData(256, 10, 6.0, 1.0, 12, 10, 50, 5, 8, 3.0, now);
        Assert.Equal(70, low.Score);
        Assert.Equal(0, HealthSnapshot.FromLiveData(10, 5, 20, 10, 0, 0, 0, 0, 0, 0, now).OtherUsedGb);
    }

    [Fact]
    public void MainViewModel_LiveHome_And_LoadErrorBoundaries_Work_Cleanly()
    {
        Loc.Apply("zh-Hans");
        const long gib = 1024L * 1024 * 1024;
        var main = new MainViewModel(
            HealthSnapshot.Sample,
            new AppSettings { Shell = ShellMode.Simple },
            () => { },
            Page.Home,
            new StubSecurityReader(),
            new StubSystemMeter(diskUsed: 300 * gib, diskTotal: 500 * gib),
            new ScanSession((_, _) => new ScanSnapshot(Guid.NewGuid(), DateTimeOffset.UtcNow, "u", "v1", ScanStatus.Complete, [], [])),
            isTestRoot: false,
            processReader: new ThrowingProcessReader(),
            executeProcessClose: (_, _, _, _) => new(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, false, 0, 0, 0, []),
            startupReader: new ThrowingStartupReader(),
            executeStartup: (_, _) => new(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 0, 0, 0, []),
            installedAppReader: new ThrowingAppReader(),
            executeUninstall: (a, _) => new(a.AppId, a.AppName, UninstallStatus.Launched),
            leftoverReader: new ThrowingLeftoverReader(),
            executeLeftoverRemove: (_, _) => new(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 0, 0, 0, []));

        // Startup must NOT crash when readers throw; home uses live meter (200/500 GB, 100 score).
        Assert.True(main.IsRealHome);
        Assert.True(main.ShowsThisPc);
        Assert.Equal(100, main.Score);
        Assert.Equal(500, main.Snapshot.DiskTotalGb);
        Assert.Equal(200, main.Snapshot.DiskFreeGb);
        Assert.Empty(main.Boost.Rows);
        Assert.Empty(main.Startup.Suggested);
        Assert.Empty(main.Uninstall.Rows);
        Assert.Empty(main.Leftovers.Rows);
        Assert.Equal(Loc.Get("Classic_TitlePerfect"), main.ScoreTitle);
    }

    [Fact]
    public void ApprovalGate_Enforces_MaxRisk_Across_All_ActionKinds_And_CleanScope_Identifies_InternalStores()
    {
        var gate = new ApprovalGate(maxRisk: Risk.Low);
        var plan = new OperationPlan([new PlanEntry("custom-action", ActionKind.RemoveLeftover) { Risk = Risk.Review }]);
        var snapshot = new ScanSnapshot(Guid.NewGuid(), DateTimeOffset.UtcNow, "u", "v1", ScanStatus.Complete, [], []);
        Assert.False(gate.Propose(plan, snapshot));

        var tempRoot = Path.Combine(Path.GetTempPath(), "opcm-s6-scope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var local = Path.Combine(tempRoot, "local");
            var appData = Path.Combine(local, "openPCManager");
            var journal = Path.Combine(appData, "journal");
            var quarantine = Path.Combine(appData, "quarantine");
            var startupBk = Path.Combine(appData, "startup-backups");
            var puaBk = Path.Combine(appData, "pua-backup");
            var leftoverBk = Path.Combine(appData, "leftover-backups");
            Directory.CreateDirectory(journal);
            Directory.CreateDirectory(quarantine);
            Directory.CreateDirectory(startupBk);
            Directory.CreateDirectory(puaBk);
            Directory.CreateDirectory(leftoverBk);

            string? Known(string t) => t.ToUpperInvariant() switch
            {
                "%LOCALAPPDATA%" => local,
                "%USERPROFILE%" => Path.Combine(tempRoot, "profile"),
                _ => null,
            };
            var lowRules = OpenPCManager.Windows.RuleCatalog.All.Where(r => r.Risk == Risk.Low).ToList();
            var scope = CleanScope.ForRealUser(Known, lowRules, journal, quarantine, Path.GetFullPath, startupBk, puaBk, leftoverBk);
            Assert.True(scope.IsInternalStorePath(Path.Combine(journal, "op.jsonl")));
            Assert.True(scope.IsInternalStorePath(Path.Combine(quarantine, "entry.bin")));
            Assert.True(scope.IsInternalStorePath(Path.Combine(startupBk, "st-1234.json")));
            Assert.True(scope.IsInternalStorePath(Path.Combine(puaBk, "pua-original.json")));
            Assert.True(scope.IsInternalStorePath(Path.Combine(leftoverBk, "lo-1234.json")));
            Assert.False(scope.IsInternalStorePath(Path.Combine(local, "Temp", "file.tmp")));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task OverlayViewModel_Reports_Execution_InvalidOperationException_As_Failure_Not_Expired()
    {
        Loc.Apply("zh-Hans");
        var finished = false;
        var overlay = new OverlayViewModel();
        var item = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.ContextMenuCurrentUser, @"HKCU\Software\Classes\*\shell\Old", @"C:\Old.exe"),
            "Old", LeftoverKind.ContextMenuCurrentUser, LeftoverScope.CurrentUser,
            false, @"HKCU\Software\Classes\*\shell\Old", @"C:\Old.exe", "target_missing", "HKCU", @"Software\Classes\*\shell\Old");
        overlay.RequestLeftoverChange([item], (_, _) => throw new InvalidOperationException("engine failure"), () => finished = true);

        await overlay.ConfirmCommand.ExecuteAsync(null);
        Assert.True(overlay.IsResult);
        Assert.True(overlay.IsFailedResult);
        Assert.False(overlay.IsPreview);
        Assert.True(finished);
    }

    [Fact]
    public void FourLanguage_Resx_Files_Have_Complete_Key_And_Placeholder_Parity()
    {
        var dir = FindResourcesDirectory();
        var enMap = LoadResx(Path.Combine(dir, "Strings.resx"));
        Assert.NotEmpty(enMap);

        foreach (var file in new[] { "Strings.zh-Hans.resx", "Strings.zh-Hant.resx", "Strings.de.resx" })
        {
            var fullPath = Path.Combine(dir, file);
            Assert.True(File.Exists(fullPath), $"Missing localization file: {fullPath}");
            var other = LoadResx(fullPath);

            var missing = enMap.Keys.Except(other.Keys).ToList();
            var extra = other.Keys.Except(enMap.Keys).ToList();
            Assert.True(missing.Count == 0, $"{file} missing keys: {string.Join(", ", missing.Take(10))}");
            Assert.True(extra.Count == 0, $"{file} extra keys: {string.Join(", ", extra.Take(10))}");

            foreach (var (key, enVal) in enMap)
            {
                var localized = other[key];
                Assert.False(string.IsNullOrWhiteSpace(localized), $"{file} has empty value for '{key}'");
                var enPh = PlaceholderRegex().Matches(enVal).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();
                var locPh = PlaceholderRegex().Matches(localized).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();
                Assert.Equal(enPh, locPh);
            }
        }

        Assert.Contains("zh-Hant", AppSettings.Languages);
        Assert.Contains("de", AppSettings.Languages);
    }

    private sealed class StubBootReader(BootTimeSnapshot snap) : IBootTimeReader
    {
        public Task<BootTimeSnapshot> ReadAsync(int maxBoots = 30, CancellationToken cancel = default) => Task.FromResult(snap);
    }

    [Fact]
    public async Task Home_And_BootTrend_Use_Singular_Copy_When_Count_Is_One()
    {
        var previous = CultureInfo.CurrentUICulture.Name;
        Loc.Apply("en");
        try
        {
            var now = DateTimeOffset.UtcNow;
            const long gib = 1024L * 1024 * 1024;
            var security = new StubSecurityReader();
            var meter = new StubSystemMeter(diskUsed: 200 * gib, diskTotal: 500 * gib);
            var scans = new ScanSession((_, _) => new ScanSnapshot(Guid.NewGuid(), now, "u", "v1", ScanStatus.Complete, [], []));
            var singleSnapshot = new HealthSnapshot(
                DiskTotalGb: 500,
                DiskFreeGb: 300,
                CleanableGb: 0.2,
                NeedsReviewGb: 0.1,
                StartupEnabled: 3,
                StartupSuggested: 1,
                InstalledApps: 20,
                Leftovers: 1,
                BackgroundApps: 2,
                BackgroundMemoryGb: 0.5,
                Issues: [new HealthIssue(IssueKind.SlowStartup, 1)],
                CheckedAt: now);
            var singleMain = new MainViewModel(singleSnapshot, new AppSettings { Shell = ShellMode.Classic }, () => { }, Page.Home, security, meter, scans);
            Assert.Equal("Your PC is in good shape. 1 thing can be improved.", singleMain.ScoreTitle);
            Assert.Single(singleMain.Issues);
            Assert.Equal("1 startup app slows down sign-in", singleMain.Issues[0].Text);
            Assert.Equal("-1 point", singleMain.Issues[0].Deduction);
            singleMain.Detach();

            var singleLeftover = singleSnapshot with
            {
                Issues = [new HealthIssue(IssueKind.Leftovers, 1)],
            };
            var singleLeftoverMain = new MainViewModel(singleLeftover, new AppSettings { Shell = ShellMode.Classic }, () => { }, Page.Home, security, meter, scans);
            Assert.Equal("1 leftover from uninstalled software", singleLeftoverMain.Issues[0].Text);
            Assert.Equal("-1 point", singleLeftoverMain.Issues[0].Deduction);
            singleLeftoverMain.Detach();

            var pluralSnapshot = new HealthSnapshot(
                DiskTotalGb: 500,
                DiskFreeGb: 300,
                CleanableGb: 0.2,
                NeedsReviewGb: 0.1,
                StartupEnabled: 3,
                StartupSuggested: 2,
                InstalledApps: 20,
                Leftovers: 2,
                BackgroundApps: 2,
                BackgroundMemoryGb: 0.5,
                Issues: [new HealthIssue(IssueKind.SlowStartup, 4), new HealthIssue(IssueKind.Leftovers, 6)],
                CheckedAt: now);
            var pluralMain = new MainViewModel(pluralSnapshot, new AppSettings { Shell = ShellMode.Classic }, () => { }, Page.Home, security, meter, scans);
            Assert.Equal("Your PC is in good shape. 2 things can be improved.", pluralMain.ScoreTitle);
            Assert.Equal("2 startup apps slow down sign-in", pluralMain.Issues[0].Text);
            Assert.Equal("-4 points", pluralMain.Issues[0].Deduction);
            Assert.Equal("2 leftovers from uninstalled software", pluralMain.Issues[1].Text);
            Assert.Equal("-6 points", pluralMain.Issues[1].Deduction);
            pluralMain.Detach();

            var boot1 = new BootRecord("b1", now.AddMinutes(-10), 9_800, 4_000, 5_800, BootMetricKind.DiagnosticsBootDuration, BootKind.ColdBoot, BootTelemetrySource.DiagnosticsPerformance);
            var boot2 = new BootRecord("b2", now.AddMinutes(-5), 10_200, 4_200, 6_000, BootMetricKind.DiagnosticsBootDuration, BootKind.ColdBoot, BootTelemetrySource.DiagnosticsPerformance);
            var snap1 = new BootTimeSnapshot(
                now,
                BootTelemetrySource.DiagnosticsPerformance,
                new BootChannelReport("diag", BootChannelStatus.Available),
                new BootChannelReport("sys", BootChannelStatus.Skipped),
                new BootChannelReport("wl", BootChannelStatus.Skipped),
                FastStartupConfigured: true,
                LastReportedFirmwarePostMs: null,
                RecentBoots: [boot1],
                SlowApps: [],
                Trend: new BootTrendSummary(BootMetricKind.DiagnosticsBootDuration, BootKind.ColdBoot, 9_800, null, null, 9_800, 9_800, 1));
            var s1 = new BootHistorySession(new StubBootReader(snap1));
            var vm1 = new BootTrendViewModel(s1, () => { });
            await s1.RefreshAsync();
            Assert.Equal("1 comparable boot", vm1.SampleRangeText);
            vm1.Detach();

            var snap2 = snap1 with
            {
                RecentBoots = [boot1, boot2],
                Trend = new BootTrendSummary(BootMetricKind.DiagnosticsBootDuration, BootKind.ColdBoot, 10_200, 9_800, 400, 9_800, 10_200, 2),
            };
            var s2 = new BootHistorySession(new StubBootReader(snap2));
            var vm2 = new BootTrendViewModel(s2, () => { });
            await s2.RefreshAsync();
            Assert.Equal("2 comparable boots", vm2.SampleRangeText);
            vm2.Detach();
        }
        finally
        {
            Loc.Apply(string.IsNullOrEmpty(previous) ? null : previous);
        }
    }

    [Fact]
    public void HighContrast_Palette_Populates_All_Brushes_Without_Errors()
    {
        var dict = new ResourceDictionary();
        Palette.Apply(dict, dark: false, highContrast: true);
        Assert.NotNull(dict["GroundBrush"]);
        Assert.NotNull(dict["InkBrush"]);
        Assert.NotNull(dict["BrandBrush"]);
        Assert.NotNull(dict["ApplicationBackgroundBrush"]);
        Assert.NotNull(dict["TextFillColorPrimaryBrush"]);

        Palette.Apply(dict, dark: true, highContrast: true);
        Assert.NotNull(dict["SelectedLineBrush"]);
        Assert.NotNull(dict["ReviewBrush"]);
    }

    private static string FindResourcesDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "src", "OpenPCManager.App", "Resources");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/OpenPCManager.App/Resources.");
    }

    private static Dictionary<string, string> LoadResx(string path)
    {
        var doc = XDocument.Load(path);
        return doc.Root!.Elements("data")
            .ToDictionary(
                e => (string)e.Attribute("name")!,
                e => e.Element("value")?.Value ?? "",
                StringComparer.Ordinal);
    }
}
