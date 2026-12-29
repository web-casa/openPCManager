using System.Text.Json;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Uninstall;
using Xunit;

namespace OpenPCManager.Tests;

public class V070Batch2Tests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 29, 8, 0, 0, TimeSpan.Zero);

    // ==================== Feature A: Boot Time History & Trend ====================

    [Fact]
    public void BootEventCorrelator_DiagnosticsAndSlowAppLinking_SanitizesPaths()
    {
        var e100 = new List<RawBootEvent>
        {
            new("Diag", "Diag", 100, 1, BaseTime.AddSeconds(30), BaseTime, BootDurationMs: 25000, MainPathMs: 12000, PostBootMs: 13000, BootTypeCode: 0),
        };
        var e101 = new List<RawBootEvent>
        {
            new("Diag", "Diag", 101, 2, BaseTime.AddSeconds(45), FileName: @"C:\Users\secret\AppData\Local\SlowApp\slow.exe", DisplayName: "SlowApp", TotalTimeMs: 8500, DegradationTimeMs: 3500),
            // Outside window (> 600s) — must NOT link
            new("Diag", "Diag", 101, 3, BaseTime.AddSeconds(900), FileName: "unrelated.exe", DisplayName: "Unrelated", TotalTimeMs: 9000, DegradationTimeMs: 4000),
        };

        var (boots, slow) = BootEventCorrelator.CorrelateDiagnostics(e100, e101);
        Assert.Single(boots);
        Assert.Equal(BootMetricKind.DiagnosticsBootDuration, boots[0].MetricKind);
        Assert.Equal(BootKind.ColdBoot, boots[0].Kind);
        Assert.Equal(12000, boots[0].MainPathMs);
        Assert.Equal(13000, boots[0].PostBootMs);

        Assert.Single(slow);
        Assert.Equal("slow.exe", slow[0].FileName);
        Assert.DoesNotContain("secret", slow[0].FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(boots[0].BootInstanceKey, slow[0].BootInstanceKey);
    }

    [Fact]
    public void BootEventCorrelator_FallbackFiltersForeignUserAndClockJumps()
    {
        var mySid = "S-1-5-21-1000-1001";
        var otherSid = "S-1-5-21-1000-1002";

        var sys = new List<RawBootEvent>
        {
            new("System", "Microsoft-Windows-Kernel-General", 12, 1, BaseTime, BaseTime),
            new("System", "Microsoft-Windows-Kernel-Boot", 27, 2, BaseTime.AddSeconds(1), BootTypeCode: 1),
            new("System", "EventLog", 6005, 3, BaseTime.AddSeconds(8)),
            // Second boot with negative clock jump before next event
            new("System", "Microsoft-Windows-Kernel-General", 12, 4, BaseTime.AddMinutes(30), BaseTime.AddMinutes(30)),
            new("System", "EventLog", 6005, 5, BaseTime.AddMinutes(29)),
        };

        var wl = new List<RawBootEvent>
        {
            // Foreign user shell finish must be ignored!
            new("Winlogon", "Microsoft-Windows-Winlogon", 812, 10, BaseTime.AddSeconds(11), WinlogonEventCode: 12, UserSid: otherSid),
            // Current user shell finish at +14s
            new("Winlogon", "Microsoft-Windows-Winlogon", 812, 11, BaseTime.AddSeconds(14), WinlogonEventCode: 12, UserSid: mySid),
        };

        var records = BootEventCorrelator.CorrelateSystemFallback(sys, wl, mySid);
        Assert.Single(records);
        Assert.Equal(BootMetricKind.SystemToShell, records[0].MetricKind);
        Assert.Equal(14000, records[0].DurationMs);
        Assert.Equal(BootKind.FastStartup, records[0].Kind);
        Assert.Null(records[0].MainPathMs);
        Assert.Null(records[0].PostBootMs);
    }

    [Fact]
    public void BootTrendCalculator_NeverMixesMetricsOrBootKinds_AndExcludesLatestFromBaseline()
    {
        var records = new List<BootRecord>
        {
            // Different metric (must NOT contaminate Diagnostics baseline)
            new("s1", BaseTime.AddDays(-5), 9000, null, null, BootMetricKind.SystemToEventLogReady, BootKind.ColdBoot, BootTelemetrySource.SystemEventEstimate),
            // Different boot kind (must NOT contaminate ColdBoot baseline)
            new("f1", BaseTime.AddDays(-4), 10000, 5000, 5000, BootMetricKind.DiagnosticsBootDuration, BootKind.FastStartup, BootTelemetrySource.DiagnosticsPerformance),
            // Comparable ColdBoot Diagnostics records
            new("d1", BaseTime.AddDays(-3), 20000, 10000, 10000, BootMetricKind.DiagnosticsBootDuration, BootKind.ColdBoot, BootTelemetrySource.DiagnosticsPerformance),
            new("d2", BaseTime.AddDays(-2), 24000, 12000, 12000, BootMetricKind.DiagnosticsBootDuration, BootKind.ColdBoot, BootTelemetrySource.DiagnosticsPerformance),
            new("d3", BaseTime.AddDays(-1), 26000, 13000, 13000, BootMetricKind.DiagnosticsBootDuration, BootKind.ColdBoot, BootTelemetrySource.DiagnosticsPerformance),
        };

        var trend = BootTrendCalculator.ComputeTrend(records);
        Assert.NotNull(trend);
        Assert.Equal(BootMetricKind.DiagnosticsBootDuration, trend!.MetricKind);
        Assert.Equal(BootKind.ColdBoot, trend.BootKind);
        Assert.Equal(3, trend.ComparableSampleCount);
        Assert.Equal(26000, trend.LatestMs);
        // Prior average of [20000, 24000] = 22000, delta = +4000
        Assert.Equal(22000, trend.AveragePriorMs);
        Assert.Equal(4000, trend.DeltaVsPriorAvgMs);
    }

    [Fact]
    public void BootHistoryStore_DedupsRotatesAndPersistsNoSlowAppNames()
    {
        var temp = Directory.CreateTempSubdirectory("opcm-boot-store-");
        try
        {
            var path = Path.Combine(temp.FullName, "boot-history.json");
            var store = new BootHistoryStore(path);

            var batch1 = new List<BootRecord>
            {
                new("sys-1", BaseTime, 15000, null, null, BootMetricKind.SystemToShell, BootKind.ColdBoot, BootTelemetrySource.SystemEventEstimate),
            };
            store.MergeAndSave(batch1);

            var many = Enumerable.Range(0, 75)
                .Select(i => new BootRecord(
                    $"d-{i}", BaseTime.AddHours(i + 1), 18000 + i * 100, 9000, 9000 + i * 100,
                    BootMetricKind.DiagnosticsBootDuration, BootKind.ColdBoot, BootTelemetrySource.DiagnosticsPerformance))
                .ToList();
            var merged = store.MergeAndSave(many);

            Assert.Equal(BootHistoryStore.MaxEntries, merged.Count);
            var rawJson = File.ReadAllText(path);
            Assert.Contains("\"SchemaVersion\": 1", rawJson);
            Assert.DoesNotContain("UserSid", rawJson);
            Assert.DoesNotContain("Degradation", rawJson);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    // ==================== Feature B: App Storage Footprint ====================

    [Fact]
    public void AppStoragePathPolicy_BlocksSharedContainers_AllowsAppSubdirs_LeavesUninstallSetUnchanged()
    {
        var policy = AppStoragePathPolicy.CreateDefault(
            programFiles: @"C:\Program Files",
            programFilesX86: @"C:\Program Files (x86)",
            programData: @"C:\ProgramData",
            userProfile: @"C:\Users\Alice",
            localAppData: @"C:\Users\Alice\AppData\Local",
            appData: @"C:\Users\Alice\AppData\Roaming",
            windows: @"C:\Windows");

        Assert.False(policy.IsClaimableAppDirectory(@"C:\Users\Alice\AppData\Local\Packages"));
        Assert.False(policy.IsClaimableAppDirectory(@"C:\Users\Alice\AppData\Local\Microsoft"));
        Assert.False(policy.IsClaimableAppDirectory(@"C:\Program Files\WindowsApps"));
        Assert.False(policy.IsClaimableAppDirectory(@"C:\Windows\System32"));

        Assert.True(policy.IsClaimableAppDirectory(@"C:\Users\Alice\AppData\Local\Packages\MyApp_12345"));
        Assert.True(policy.IsClaimableAppDirectory(@"C:\Users\Alice\AppData\Local\Microsoft\Edge\User Data"));
        Assert.True(policy.IsClaimableAppDirectory(@"C:\Program Files\WindowsApps\MyApp_1.0_x64__12345"));

        // Existing uninstall ProtectedFolderSet remains strictly untouched!
        var uninstallProtected = ProtectedFolderSet.CreateDefault();
        Assert.Contains(uninstallProtected.SubtreeBlockedRoots, p => p.EndsWith(@"\Packages", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(uninstallProtected.SubtreeBlockedRoots, p => p.EndsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AppStorageCorrelator_StoreMultiVersionSamePfn_AndChromiumProfileSplit()
    {
        var fs = new FakeStorageFs(
        [
            @"C:\Users\Alice\AppData\Local\Packages\Contoso.App_abc123",
            @"C:\Users\Alice\AppData\Local\Google\Chrome\User Data",
        ]);
        var policy = AppStoragePathPolicy.CreateDefault(
            @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData",
            @"C:\Users\Alice", @"C:\Users\Alice\AppData\Local", @"C:\Users\Alice\AppData\Roaming", @"C:\Windows");
        var roots = new AppStorageEnvironmentRoots(@"C:\Users\Alice\AppData\Local", @"C:\Users\Alice\AppData\Roaming", @"C:\ProgramData");

        var apps = new List<AppCatalogItem>
        {
            new("Store:v1", "store:pfn", "Contoso App", "Contoso", "1.0", AppInstallKind.Store, AppRegistryScope.StoreCurrentUser, null, null, "Contoso.App_1.0_x64__abc123", "Contoso.App_abc123", null, false),
            new("Store:v2", "store:pfn", "Contoso App", "Contoso", "2.0", AppInstallKind.Store, AppRegistryScope.StoreCurrentUser, null, null, "Contoso.App_2.0_x64__abc123", "Contoso.App_abc123", null, false),
            new("HKLM:Chrome", "chrome", "Google Chrome", "Google LLC", "130", AppInstallKind.Desktop, AppRegistryScope.LocalMachine64, 500_000_000, null, null, null, null, false),
        };

        var plan = AppStorageCorrelator.BuildPlan(apps, roots, policy, fs);
        Assert.Single(plan.Claims, c => c.Path.EndsWith(@"Packages\Contoso.App_abc123", StringComparison.OrdinalIgnoreCase));

        var chromeClaim = Assert.Single(plan.Claims, c => c.Path.EndsWith(@"Google\Chrome\User Data", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AppStorageBucketKind.Cache, AppStorageCorrelator.ClassifyBucket(chromeClaim, @"Default\Cache\data_0"));
        Assert.Equal(AppStorageBucketKind.Cache, AppStorageCorrelator.ClassifyBucket(chromeClaim, @"Profile 1\Code Cache\js"));
        Assert.Equal(AppStorageBucketKind.UserData, AppStorageCorrelator.ClassifyBucket(chromeClaim, @"Default\IndexedDB\db"));
        Assert.Equal(AppStorageBucketKind.UserData, AppStorageCorrelator.ClassifyBucket(chromeClaim, @"Default\Extensions\abc"));
        Assert.Equal(AppStorageBucketKind.UserData, AppStorageCorrelator.ClassifyBucket(chromeClaim, @"Default\Logs\run.log"));
    }

    [Fact]
    public void BoundedStorageScanner_DedupsHardlinks_KeepsEstimatesSeparate_AndRespectsBudget()
    {
        var sharedId = new FileIdentity(1, 0, 999);
        var fs = new FakeStorageFs(
        [
            @"C:\Apps\AppA",
            @"C:\Apps\AppB",
        ]);
        fs.AddFile(@"C:\Apps\AppA", "a.bin", 1000, new FileIdentity(1, 0, 1));
        fs.AddFile(@"C:\Apps\AppA", "shared.dll", 500, sharedId);
        fs.AddFile(@"C:\Apps\AppB", "b.bin", 2000, new FileIdentity(1, 0, 2));
        fs.AddFile(@"C:\Apps\AppB", "shared.dll", 500, sharedId);

        var apps = new List<AppCatalogItem>
        {
            new("A", "a", "AppA", "Pub", "1.0", AppInstallKind.Desktop, AppRegistryScope.CurrentUser, 999_999, @"C:\Apps\AppA", null, null, null, false),
            new("B", "b", "AppB", "Pub", "1.0", AppInstallKind.Desktop, AppRegistryScope.CurrentUser, null, @"C:\Apps\AppB", null, null, null, false),
        };
        var policy = AppStoragePathPolicy.CreateDefault(
            @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData",
            @"C:\Users\Alice", @"C:\Users\Alice\AppData\Local", @"C:\Users\Alice\AppData\Roaming", @"C:\Windows");
        var plan = AppStorageCorrelator.BuildPlan(apps, new(@"C:\Users\Alice\AppData\Local", @"C:\Users\Alice\AppData\Roaming", @"C:\ProgramData"), policy, fs);

        var scanner = new BoundedStorageScanner(fs, new AppStorageScanBudget(MaxTotalFiles: 100, MaxTotalDirectories: 50, MaxFilesPerRoot: 50, MaxDepth: 5, MaxConcurrency: 1));
        var snap = scanner.Scan(plan, cancel: TestContext.Current.CancellationToken);

        // Unique measured bytes = 1000 + 2000 + 500 (shared counted ONCE, NOT twice!)
        Assert.Equal(3500, snap.TotalMeasuredBytes);
        Assert.Equal(500, snap.TotalSharedBytes);
        // Registry estimate stays strictly separate!
        Assert.Equal(999_999, snap.TotalRegistryEstimatedBytes);

        // Budget truncation sets Partial
        var tight = new BoundedStorageScanner(fs, new AppStorageScanBudget(MaxTotalFiles: 2, MaxTotalDirectories: 50, MaxFilesPerRoot: 50, MaxDepth: 5, MaxConcurrency: 1));
        var partialSnap = tight.Scan(plan, cancel: TestContext.Current.CancellationToken);
        Assert.True(partialSnap.Partial);
    }

    [Fact]
    public void AppStorageCorrelator_LocalAppDataProgramsAndParentChildOverlap_NoDoubleCount()
    {
        var fs = new FakeStorageFs(
        [
            @"C:\Users\Alice\AppData\Local\Programs\MyTool",
            @"C:\Apps\Suite",
            @"C:\Apps\Suite\Plugin",
        ]);
        fs.AddFile(@"C:\Users\Alice\AppData\Local\Programs\MyTool", "mytool.exe", 4000, new FileIdentity(1, 0, 10));
        fs.AddFile(@"C:\Apps\Suite", "suite.exe", 3000, new FileIdentity(1, 0, 11));
        fs.AddFile(@"C:\Apps\Suite\Plugin", "plugin.dll", 1200, new FileIdentity(1, 0, 12));

        var apps = new List<AppCatalogItem>
        {
            new("T", "t", "MyTool", "Acme", "1.0", AppInstallKind.Desktop, AppRegistryScope.CurrentUser, null, @"C:\Users\Alice\AppData\Local\Programs\MyTool", null, null, null, false),
            new("S", "s", "Suite", "Acme", "1.0", AppInstallKind.Desktop, AppRegistryScope.LocalMachine64, null, @"C:\Apps\Suite", null, null, null, false),
            new("P", "p", "Plugin", "Acme", "1.0", AppInstallKind.Desktop, AppRegistryScope.LocalMachine64, null, @"C:\Apps\Suite\Plugin", null, null, null, false),
        };
        var policy = AppStoragePathPolicy.CreateDefault(
            @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData",
            @"C:\Users\Alice", @"C:\Users\Alice\AppData\Local", @"C:\Users\Alice\AppData\Roaming", @"C:\Windows");
        var plan = AppStorageCorrelator.BuildPlan(apps, new(@"C:\Users\Alice\AppData\Local", @"C:\Users\Alice\AppData\Roaming", @"C:\ProgramData"), policy, fs);

        Assert.Single(plan.Claims, c => c.Path.EndsWith(@"Programs\MyTool", StringComparison.OrdinalIgnoreCase) && c.DefaultBucket == AppStorageBucketKind.InstallBinary);
        var suiteClaim = Assert.Single(plan.Claims, c => string.Equals(c.Path, @"C:\Apps\Suite", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(suiteClaim.ExcludedSubPaths, p => string.Equals(p, @"C:\Apps\Suite\Plugin", StringComparison.OrdinalIgnoreCase));

        var scanner = new BoundedStorageScanner(fs, new AppStorageScanBudget(MaxConcurrency: 1));
        var snap = scanner.Scan(plan, cancel: TestContext.Current.CancellationToken);
        // 4000 + 3000 + 1200 = 8200 (zero double count!)
        Assert.Equal(8200, snap.TotalMeasuredBytes);
        Assert.Equal(0, snap.TotalSharedBytes);
    }

    [Fact]
    public async Task BootHistorySession_StaleRunDoesNotOverwriteNewerSnapshot()
    {
        var firstGate = new TaskCompletionSource();
        var call = 0;
        var reader = new FakeBootReader(async (max, ct) =>
        {
            if (Interlocked.Increment(ref call) == 1)
            {
                await firstGate.Task.WaitAsync(ct);
                return MakeBootSnapshot(durationMs: 99999);
            }

            return MakeBootSnapshot(durationMs: 12000);
        });

        var session = new BootHistorySession(reader);
        var run1 = session.RefreshAsync();
        await Task.Delay(20, TestContext.Current.CancellationToken);
        var run2 = session.RefreshAsync();
        await run2;

        firstGate.TrySetResult();
        await run1;

        Assert.Equal(BootSessionPhase.Ready, session.Phase);
        Assert.Equal(12000, session.Snapshot?.RecentBoots[0].DurationMs);
    }

    [Fact]
    public async Task DiagnosticsViewModel_NotScannedSources_ReportedAsPartial_AndExportContainsNoRawPathsOrAppNames()
    {
        var meter = new StubMeter();
        var vm = new DiagnosticsViewModel(
            meter,
            () => new HealthSnapshot(256, 128, 4, 2, 3, 1, 20, 0, 5, 1.2, []),
            _ => { },
            getBootSummary: () => ("NotScanned", ""),
            getAppStorageSummary: () => ("NotScanned", 0, 0, 0, false));

        await vm.RunSymptomAsync(OpenPCManager.Core.Diagnostics.DiagnosticSymptom.SlowBoot);
        Assert.Equal(App.Loc.Get("Diag_Summary_Partial"), vm.ResultSummary);

        await vm.RunSymptomAsync(OpenPCManager.Core.Diagnostics.DiagnosticSymptom.DiskFull);
        Assert.Equal(App.Loc.Get("Diag_Summary_Partial"), vm.ResultSummary);

        var md = OpenPCManager.Core.Diagnostics.DiagnosticReportExporter.ToMarkdown(
            new OpenPCManager.Core.Diagnostics.RedactedDiagnosticSnapshot(
                BaseTime, "0.6.0", "Windows 11", "ARM64", 95,
                128_000_000_000, 256_000_000_000, 12.5,
                6_000_000_000, 16_000_000_000,
                3, 1, 5, 1_200_000_000,
                "OK", "Offline", "Healthy", ["dotnet 11"]),
            userProfile: @"C:\Users\Alice",
            userName: "Alice");
        Assert.DoesNotContain(@"C:\Users\Alice", md, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Google Chrome", md, StringComparison.OrdinalIgnoreCase);
    }

    private static BootTimeSnapshot MakeBootSnapshot(int durationMs) => new(
        BaseTime,
        BootTelemetrySource.DiagnosticsPerformance,
        new BootChannelReport("Diag", BootChannelStatus.Available),
        new BootChannelReport("Sys", BootChannelStatus.Available),
        new BootChannelReport("Wl", BootChannelStatus.Available),
        true,
        1200,
        [new BootRecord($"d-{durationMs}", BaseTime, durationMs, durationMs / 2, durationMs / 2, BootMetricKind.DiagnosticsBootDuration, BootKind.ColdBoot, BootTelemetrySource.DiagnosticsPerformance)],
        [],
        null);

    private sealed class FakeBootReader(Func<int, CancellationToken, Task<BootTimeSnapshot>> run) : IBootTimeReader
    {
        public Task<BootTimeSnapshot> ReadAsync(int maxBoots = 30, CancellationToken cancel = default) => run(maxBoots, cancel);
    }

    private sealed class StubMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(20.0, 4_000_000_000, 16_000_000_000, 50_000_000_000, 100_000_000_000, 0, 0);
    }

    [Fact]
    public async Task AppStorageSession_CancelPreservesPreviousSnapshot()
    {
        var firstSnap = new AppStorageSnapshot(BaseTime, [], 1, 1, 0, 100, 0, 50, 50, 0, 200, false);
        var call = 0;
        var analyzer = new FakeAnalyzer(async (prog, ct) =>
        {
            if (Interlocked.Increment(ref call) == 1)
            {
                return firstSnap;
            }

            await Task.Delay(5000, ct);
            return firstSnap with { TotalMeasuredBytes = 999 };
        });

        var session = new AppStorageSession(analyzer);
        await session.StartAsync();
        Assert.Equal(200, session.Snapshot?.TotalMeasuredBytes);

        var secondTask = session.StartAsync();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        session.Cancel();
        await secondTask;

        Assert.Equal(AppStorageSessionPhase.Cancelled, session.Phase);
        Assert.Equal(200, session.Snapshot?.TotalMeasuredBytes);
    }

    private sealed class FakeAnalyzer(Func<IProgress<(int, int, string)>?, CancellationToken, Task<AppStorageSnapshot>> run) : IAppStorageAnalyzer
    {
        public Task<AppStorageSnapshot> AnalyzeAsync(IProgress<(int Done, int Total, string CurrentApp)>? progress = null, CancellationToken cancel = default) =>
            run(progress, cancel);
    }

    private sealed class FakeStorageFs(IEnumerable<string> dirs) : IStorageFileSystem
    {
        private readonly HashSet<string> _dirs = new(dirs.Select(AppStoragePathPolicy.NormalizePath), StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<SafeDirEntry>> _children = new(StringComparer.OrdinalIgnoreCase);

        public void AddFile(string dir, string name, long bytes, FileIdentity id)
        {
            var norm = AppStoragePathPolicy.NormalizePath(dir);
            _dirs.Add(norm);
            if (!_children.TryGetValue(norm, out var list))
            {
                list = [];
                _children[norm] = list;
            }

            list.Add(new SafeDirEntry(Path.Combine(norm, name), name, false, false, false, bytes, id));
        }

        public bool IsAllowedLocalVolume(string path) => true;
        public bool DirectoryExistsSafe(string path) => _dirs.Contains(AppStoragePathPolicy.NormalizePath(path));
        public bool TryCanonicalizeSafeDirectory(string path, out string canonical)
        {
            canonical = AppStoragePathPolicy.NormalizePath(path);
            return _dirs.Contains(canonical);
        }

        public DirEnumerationResult EnumerateChildrenSafe(string canonicalDir, int maxEntries, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var list = _children.TryGetValue(AppStoragePathPolicy.NormalizePath(canonicalDir), out var entries) ? entries : [];
            return new DirEnumerationResult(list.Take(maxEntries).ToList(), false, list.Count > maxEntries);
        }
    }
}
