using System.Reflection;
using System.Xml.Linq;
using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using OpenPCManager.Core.SystemClean;
using OpenPCManager.Core.Tidy;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class StageV05M1Tests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-v05m1-");

    public void Dispose() => _tempDir.Delete(recursive: true);

    [Fact]
    public void HelperRequest_CleanSystemCache_ValidatesStrictlyAndRejectsExtraParams()
    {
        foreach (var target in Enum.GetValues<SystemCacheTargetId>())
        {
            var req = HelperRequest.CleanSystemCache(target);
            Assert.True(req.Validate(out var reason), reason);
        }

        Assert.False(new HelperRequest(HelperOperation.CleanSystemCache).Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.CleanSystemCache, SystemCacheTarget: (SystemCacheTargetId)99).Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.CleanSystemCache, SystemCacheTarget: SystemCacheTargetId.WindowsUpdateDownload, ServiceName: "wuauserv").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.ReadStorageReliability, SystemCacheTarget: SystemCacheTargetId.ComponentStoreCleanup).Validate(out _));
    }

    [Fact]
    public void HelperDispatcher_And_HelperEngine_RouteCleanSystemCache_SingleUse()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 28, 14, 0, 0, TimeSpan.Zero));
        var backend = new FakeHelperBackend();
        var dispatcher = new HelperDispatcher(backend, clock);

        var bad = dispatcher.Dispatch(new HelperRequest(HelperOperation.CleanSystemCache, SystemCacheTarget: (SystemCacheTargetId)99));
        Assert.Equal(HelperStatus.Rejected, bad.Status);

        var transport = new FakeHelperTransport(dispatcher);
        var engine = new HelperEngine(transport, null, null, clock);
        var gate = new ApprovalGate(clock);
        var req = HelperRequest.CleanSystemCache(SystemCacheTargetId.WindowsUpdateDownload);

        Assert.True(gate.ProposeHelperAction(req));
        var approval = gate.ApproveHelperAction(req);
        Assert.NotNull(approval);
        Assert.Null(gate.ApproveHelperAction(req));

        var resp = engine.ExecuteSystemCacheClean(approval, TestContext.Current.CancellationToken);
        Assert.Equal(HelperStatus.Succeeded, resp.Status);
        Assert.NotNull(resp.SystemCacheResult);
        Assert.Equal(12345, resp.SystemCacheResult.FreedBytes);
        Assert.Equal(SystemCacheTargetId.WindowsUpdateDownload, backend.LastCleaned);
        Assert.Throws<InvalidOperationException>(() => engine.ExecuteSystemCacheClean(approval, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TidyScanner_ScanEmptyDirectories_FindsLeafOnlyAndSkipsExcludedAndDriveRoot()
    {
        var scanner = new TidyScanner(new FileReader(), null, TimeProvider.System);

        // Drive root refused
        var rootRes = scanner.ScanEmptyDirectories(@"C:\", TestContext.Current.CancellationToken);
        Assert.Empty(rootRes.Items);
        Assert.True(rootRes.SkippedProtected >= 1);

        var baseDir = Path.Combine(_tempDir.FullName, "tidy-root");
        var emptyLeaf = Path.Combine(baseDir, "empty-leaf");
        var nestedParent = Path.Combine(baseDir, "parent");
        var nestedChild = Path.Combine(nestedParent, "empty-child");
        var withFile = Path.Combine(baseDir, "has-file");
        var gitEmpty = Path.Combine(baseDir, ".git");
        var nodeModulesEmpty = Path.Combine(baseDir, "node_modules");
        Directory.CreateDirectory(emptyLeaf);
        Directory.CreateDirectory(nestedChild);
        Directory.CreateDirectory(withFile);
        Directory.CreateDirectory(gitEmpty);
        Directory.CreateDirectory(nodeModulesEmpty);
        File.WriteAllText(Path.Combine(withFile, "keep.txt"), "data");

        var res = scanner.ScanEmptyDirectories(baseDir, TestContext.Current.CancellationToken);
        var found = res.Items.Select(i => i.FullPath).ToList();

        Assert.Contains(emptyLeaf, found);
        Assert.Contains(nestedChild, found);
        Assert.DoesNotContain(nestedParent, found);
        Assert.DoesNotContain(withFile, found);
        Assert.DoesNotContain(gitEmpty, found);
        Assert.DoesNotContain(nodeModulesEmpty, found);
        Assert.Equal(2, res.Items.Count);
        Assert.True(res.SkippedProtected >= 2);
    }

    [Fact]
    public void TidyScanner_ScanBrokenShortcuts_FlagsOnlyMissingLocalTargets()
    {
        var root = Path.Combine(_tempDir.FullName, "links");
        Directory.CreateDirectory(root);
        var existingTarget = Path.Combine(_tempDir.FullName, "real-app.exe");
        File.WriteAllText(existingTarget, "bin");
        var missingTarget = Path.Combine(_tempDir.FullName, "gone-app.exe");

        var brokenLnk = Path.Combine(root, "broken.lnk");
        var validLnk = Path.Combine(root, "valid.lnk");
        var uncLnk = Path.Combine(root, "unc.lnk");
        File.WriteAllBytes(brokenLnk, [1, 2, 3]);
        File.WriteAllBytes(validLnk, [1, 2, 3]);
        File.WriteAllBytes(uncLnk, [1, 2, 3]);

        var map = new Dictionary<string, ShortcutTargetInfo>(StringComparer.OrdinalIgnoreCase)
        {
            [brokenLnk] = new(true, missingTarget, false),
            [validLnk] = new(true, existingTarget, false),
            [uncLnk] = new(false, @"\\server\share\app.exe", true),
        };
        var scanner = new TidyScanner(new FileReader(), new MapShortcutResolver(map), TimeProvider.System);
        var res = scanner.ScanBrokenShortcuts([root], TestContext.Current.CancellationToken);

        Assert.Single(res.Items);
        Assert.Equal(brokenLnk, res.Items[0].FullPath);
        Assert.Equal(missingTarget, res.Items[0].BrokenTargetHint);
    }

    [Fact]
    public void ApprovedTidyRecycle_HasNoPublicConstructors_AndRechecksEmptyDirectory()
    {
        Assert.Empty(typeof(ApprovedTidyRecycle).GetConstructors(BindingFlags.Public | BindingFlags.Instance));

        var dir = Path.Combine(_tempDir.FullName, "recycle-empty");
        var nonEmpty = Path.Combine(_tempDir.FullName, "recycle-now-nonempty");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(nonEmpty);
        File.WriteAllText(Path.Combine(nonEmpty, "arrived.txt"), "x");

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 28, 14, 0, 0, TimeSpan.Zero));
        var gate = new ApprovalGate(clock);
        var targets = new List<TidyRecycleTarget>
        {
            new(dir, TidyItemKind.EmptyDirectory),
            new(nonEmpty, TidyItemKind.EmptyDirectory),
        };

        Assert.True(gate.ProposeTidyRecycle(TidyItemKind.EmptyDirectory, targets));
        var approval = gate.ApproveTidyRecycle(TidyItemKind.EmptyDirectory, targets);
        Assert.NotNull(approval);
        Assert.Null(gate.ApproveTidyRecycle(TidyItemKind.EmptyDirectory, targets));

        var mover = new FakeRecycleBinMover();
        var engine = new TidyRecycleEngine(new FileReader(), mover, null, null, clock);
        var summary = engine.Execute(approval, TestContext.Current.CancellationToken);

        Assert.Equal(2, summary.Items.Count);
        Assert.Equal(RecycleFileOutcome.Recycled, summary.Items[0].Outcome);
        Assert.Equal(RecycleFileOutcome.Skipped, summary.Items[1].Outcome);
        Assert.Equal(RecycleFileReason.Modified, summary.Items[1].Reason);
        Assert.Equal([dir], mover.RecycledDirs);
        Assert.Throws<InvalidOperationException>(() => engine.Execute(approval, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void RuleCatalog_V05M1_Has102RulesAndVersion6()
    {
        Assert.Equal("6", ScanRules.Version);
        Assert.Equal(6, RulePackPolicy.BuiltInRevision);
        Assert.Equal(33, ScanRules.Default.Count);
        Assert.Equal(69, RuleCatalog.Choices.Count);
        Assert.Equal(102, RuleCatalog.All.Count);

        var ids = RuleCatalog.All.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("dev.cursor.logs", ids);
        Assert.Contains("dev.vcpkg.archives", ids);
        Assert.Contains("app.typora.cache", ids);
        Assert.Contains("app.notepadpp.logs", ids);
        Assert.Contains("app.calibre.cache", ids);
        Assert.Contains("browser.waterfox.cache", ids);
        Assert.Contains("browser.zen.cache", ids);
    }

    [Fact]
    public void CleanupReminderEvaluator_EnforcesOptInCooldownAndPriority()
    {
        var now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var off = new AppSettings();
        Assert.False(CleanupReminderEvaluator.Evaluate(off, 1L * 1024 * 1024 * 1024, null, now).ShouldNotify);

        var onNoTray = new AppSettings { CleanupReminderEnabled = true, ShowTrayIcon = false };
        Assert.False(CleanupReminderEvaluator.Evaluate(onNoTray, 1L * 1024 * 1024 * 1024, null, now).ShouldNotify);

        var on = new AppSettings { CleanupReminderEnabled = true, ShowTrayIcon = true, LowDiskReminderThresholdGb = 20, PeriodicReminderDays = 14 };
        var low = CleanupReminderEvaluator.Evaluate(on, 10L * 1024 * 1024 * 1024, now.AddDays(-30), now);
        Assert.True(low.ShouldNotify);
        Assert.Equal(CleanupReminderKind.LowDiskSpace, low.Kind);

        var periodic = CleanupReminderEvaluator.Evaluate(on, 100L * 1024 * 1024 * 1024, now.AddDays(-15), now);
        Assert.True(periodic.ShouldNotify);
        Assert.Equal(CleanupReminderKind.PeriodicScan, periodic.Kind);

        var fresh = CleanupReminderEvaluator.Evaluate(on, 100L * 1024 * 1024 * 1024, now.AddDays(-3), now);
        Assert.False(fresh.ShouldNotify);

        var cooldown = new AppSettings
        {
            CleanupReminderEnabled = true,
            ShowTrayIcon = true,
            LowDiskReminderThresholdGb = 20,
            LastReminderShownUtc = now.AddHours(-2),
        };
        Assert.False(CleanupReminderEvaluator.Evaluate(cooldown, 1L * 1024 * 1024 * 1024, null, now).ShouldNotify);
    }

    [Fact]
    public void MainViewModel_KeepsTenClassicTabs_AndHighlightsCleanupHubForNewPages()
    {
        var scan = new ScanSession((_, _) => throw new NotSupportedException());
        var main = new MainViewModel(
            HealthSnapshot.Sample,
            new AppSettings { Shell = ShellMode.Classic },
            () => { },
            Page.Home,
            new FakeSecurityReader(),
            new FakeMeter(),
            scan,
            systemCacheReader: new FakeSystemCacheReader(),
            tidyScanner: new TidyScanner(new FileReader(), null, TimeProvider.System));

        Assert.Equal(10, main.ClassicTabs.Count);

        main.NavigateCommand.Execute(Page.SystemClean);
        Assert.True(main.IsSystemClean);
        Assert.Contains(main.ClassicTabs, t => t.Page == Page.CleanupHub && t.IsSelected);

        main.NavigateCommand.Execute(Page.TidyTools);
        Assert.True(main.IsTidyTools);
        Assert.Contains(main.ClassicTabs, t => t.Page == Page.CleanupHub && t.IsSelected);

        main.Palette.OpenCommand.Execute(null);
        Assert.Contains(main.Palette.Items, i => i.Title == Loc.Get("Title_SystemClean"));
        Assert.Contains(main.Palette.Items, i => i.Title == Loc.Get("Title_TidyTools"));
    }

    [Fact]
    public async Task SystemCleanViewModel_And_TidyViewModel_DefaultSafeState()
    {
        var overlay = new OverlayViewModel();
        var sysVm = new SystemCleanViewModel(overlay, new FakeSystemCacheReader(), executeClean: null, isInstalledBuild: false);
        await sysVm.EnsureLoadedAsync();
        Assert.True(sysVm.ShowPortableHint);
        Assert.False(sysVm.CanExecuteElevated);
        Assert.Equal(3, sysVm.Items.Count);
        Assert.All(sysVm.Items, item => Assert.False(item.CanClean));

        var root = Path.Combine(_tempDir.FullName, "vm-tidy");
        Directory.CreateDirectory(Path.Combine(root, "empty-a"));
        var tidyVm = new TidyViewModel(overlay, new TidyScanner(new FileReader(), null, TimeProvider.System), defaultEmptyDirRoot: root);
        await tidyVm.ScanCommand.ExecuteAsync(null);
        Assert.Equal(1, tidyVm.EmptyDirCount);
        Assert.Equal(0, tidyVm.SelectedCount);
        Assert.False(tidyVm.CanRecycle);
    }

    [Fact]
    public void Resx_AllFourLanguages_MatchAllKeys()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var resDir = Path.Combine(root, "src", "OpenPCManager.App", "Resources");
        static HashSet<string> Keys(string file) =>
            XDocument.Load(file).Descendants("data")
                .Select(e => e.Attribute("name")?.Value ?? "")
                .ToHashSet(StringComparer.Ordinal);

        var en = Keys(Path.Combine(resDir, "Strings.resx"));
        foreach (var file in new[] { "Strings.zh-Hans.resx", "Strings.zh-Hant.resx", "Strings.de.resx" })
        {
            var other = Keys(Path.Combine(resDir, file));
            Assert.Empty(en.Except(other));
            Assert.Empty(other.Except(en));
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class FakeMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(10, 1024, 2048, 1024, 4096, 0, 0);
    }

    private sealed class MapShortcutResolver(IReadOnlyDictionary<string, ShortcutTargetInfo> map) : IShortcutTargetResolver
    {
        public ShortcutTargetInfo Resolve(string lnkPath) =>
            map.TryGetValue(lnkPath, out var info) ? info : new(false, null, true);
    }

    private sealed class FakeRecycleBinMover : IRecycleBinMover
    {
        public List<string> RecycledDirs { get; } = [];
        public RecycleFileOutcome TryMoveToRecycleBin(string fullPath, out RecycleFileReason reason) { reason = RecycleFileReason.None; return RecycleFileOutcome.Recycled; }
        public bool IsProtectedUserFilePath(string fullPath) => false;
        public long? TryGetVolumeFreeBytes(string fullPath) => 10_000;
        public bool HasReparsePointOnPath(string fullPath) => false;
        public bool IsCloudOnly(string fullPath) => false;
        public RecycleFileOutcome TryMoveEmptyDirectoryToRecycleBin(string fullPath, out RecycleFileReason reason)
        {
            RecycledDirs.Add(fullPath);
            reason = RecycleFileReason.None;
            return RecycleFileOutcome.Recycled;
        }
    }

    private sealed class FakeSystemCacheReader : ISystemCacheReader
    {
        public SystemCacheSnapshot ReadEstimate(bool canExecuteElevated) => new(
            DateTimeOffset.UtcNow,
            [
                new(SystemCacheTargetId.WindowsUpdateDownload, SystemCachePolicy.KeyFor(SystemCacheTargetId.WindowsUpdateDownload), 512L * 1024 * 1024, 18, true, false, @"%SystemRoot%\SoftwareDistribution\Download"),
                new(SystemCacheTargetId.DeliveryOptimization, SystemCachePolicy.KeyFor(SystemCacheTargetId.DeliveryOptimization), 128L * 1024 * 1024, 6, true, false, @"%ProgramData%\Microsoft\Windows\DeliveryOptimization\Cache"),
                new(SystemCacheTargetId.ComponentStoreCleanup, SystemCachePolicy.KeyFor(SystemCacheTargetId.ComponentStoreCleanup), 0, 0, true, true, "DISM /Online /Cleanup-Image /StartComponentCleanup"),
            ],
            canExecuteElevated);
    }

    private sealed class FakeHelperTransport(HelperDispatcher dispatcher) : IHelperTransport
    {
        public bool IsAvailable => true;
        public HelperResponse Send(HelperRequest request, CancellationToken cancel = default) => dispatcher.Dispatch(request);
    }

    private sealed class FakeHelperBackend : IHelperBackend
    {
        public SystemCacheTargetId? LastCleaned { get; private set; }
        public SystemCacheCleanResult CleanSystemCache(SystemCacheTargetId target, CancellationToken cancel = default)
        {
            LastCleaned = target;
            return new(target, HelperStatus.Succeeded, 12345, 3, 1);
        }

        public bool TryFindMachineStartup(OpenPCManager.Core.Startup.StartupSourceKind source, string? valueName, string? taskPath, out OpenPCManager.Core.Startup.StartupEntry? entry) { entry = null; return false; }
        public bool TryReadMachineApprovedBytes(OpenPCManager.Core.Startup.StartupSourceKind source, string valueName, out byte[]? bytes) { bytes = null; return false; }
        public void WriteMachineApprovedBytes(OpenPCManager.Core.Startup.StartupSourceKind source, string valueName, byte[]? bytes) { }
        public bool TryReadMachineTaskEnabled(string taskPath, out bool enabled) { enabled = false; return false; }
        public void WriteMachineTaskEnabled(string taskPath, bool enabled) { }
        public DefenderPuaState ReadDefenderPuaState() => new(false, false, null, null);
        public bool TrySetDefenderPua(ProtectionMode target, out int errorCode) { errorCode = 0; return false; }
        public bool SaveOriginalPuaBackupIfAbsent(ProtectionMode originalMode, DateTimeOffset recordedAt) => false;
        public DefenderPuaBackupRecord? LoadTrustedPuaBackup() => null;
        public void DeleteTrustedPuaBackup() { }
        public bool SaveTrustedStartupBackupIfAbsent(OpenPCManager.Core.Startup.StartupBackupRecord record) => false;
        public OpenPCManager.Core.Startup.StartupBackupRecord? LoadTrustedStartupBackup(string entryId) => null;
        public void DeleteTrustedStartupBackup(string entryId) { }

        public bool TryFindMachineLeftover(OpenPCManager.Core.Leftovers.LeftoverKind kind, string? registrySubKey, string? valueName, string? taskPath, string? serviceName, out OpenPCManager.Core.Leftovers.LeftoverItem? item) { item = null; return false; }
        public OpenPCManager.Core.Leftovers.TargetCheckOutcome VerifyMachineLeftoverTargetMissing(OpenPCManager.Core.Leftovers.LeftoverItem item) => OpenPCManager.Core.Leftovers.TargetCheckOutcome.ConfirmedMissing;
        public bool TrySnapshotMachineKey(string subKey, out OpenPCManager.Core.Leftovers.RegistryKeySnapshot? snapshot) { snapshot = null; return false; }
        public bool TrySnapshotMachineRunValue(string subKey, string valueName, out OpenPCManager.Core.Leftovers.RegistryValueSnapshot? snapshot) { snapshot = null; return false; }
        public bool MachineKeyExists(string subKey) => false;
        public bool MachineRunValueExists(string subKey, string valueName) => false;
        public void DeleteMachineKeyTree(string subKey) { }
        public void DeleteMachineRunValue(string subKey, string valueName) { }
        public void RestoreMachineKey(string subKey, OpenPCManager.Core.Leftovers.RegistryKeySnapshot snapshot) { }
        public void RestoreMachineRunValue(string subKey, OpenPCManager.Core.Leftovers.RegistryValueSnapshot snapshot) { }
        public bool TryReadServiceConfig(string serviceName, out int serviceType, out int startValue, out int? delayedAutoStart) { serviceType = 0; startValue = 0; delayedAutoStart = null; return false; }
        public void WriteServiceStartConfig(string serviceName, int startValue, int? delayedAutoStart, bool updateDelayedAutoStart = false) { }
        public bool SaveTrustedLeftoverBackupIfAbsent(OpenPCManager.Core.Leftovers.LeftoverBackupRecord record) => false;
        public OpenPCManager.Core.Leftovers.LeftoverBackupRecord? LoadTrustedLeftoverBackup(string leftoverId) => null;
        public void DeleteTrustedLeftoverBackup(string leftoverId) { }
    }
}
