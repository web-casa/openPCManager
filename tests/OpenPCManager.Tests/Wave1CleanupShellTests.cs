using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Popups;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.SystemClean;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave1CleanupShellTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-wave1w2-");

    public void Dispose() => _tempDir.Delete(recursive: true);

    [Fact]
    public void CleanupExclusionStore_RoundTripAndHandlesCorruptOrMissing()
    {
        var storePath = Path.Combine(_tempDir.FullName, "exclusions", "cleanup-exclusions.json");
        var store = new CleanupExclusionStore(storePath);

        // Missing file -> empty
        Assert.Empty(store.Load());

        var entries = new List<CleanupExclusionEntry>
        {
            new("ex-1", CleanupExclusionKind.ExactPath, @"C:\Temp\keep.txt", true, "keep", DateTimeOffset.UtcNow),
            new("ex-2", CleanupExclusionKind.Extension, ".bak", true),
            new("ex-3", CleanupExclusionKind.RuleId, "browser.edge.cache", false),
            new("", CleanupExclusionKind.Extension, ".bad"), // invalid: filtered out
        };

        Assert.True(store.Save(entries));
        var loaded = store.Load();
        Assert.Equal(3, loaded.Count);
        Assert.Equal("ex-1", loaded[0].Id);
        Assert.Equal(CleanupExclusionKind.Extension, loaded[1].Kind);
        Assert.False(loaded[2].Enabled);

        // Corrupt JSON -> empty, never throws
        File.WriteAllText(storePath, "{ not valid json !!!");
        Assert.Empty(store.Load());
    }

    [Fact]
    public void CleanupExclusionMatcher_NormalizesPathsAndMatchesAllKinds()
    {
        Assert.Equal(@"C:\Users\Alice\Cache", CleanupExclusionMatcher.NormalizeWindowsPath(@"\\?\c:/Users//Alice\Sub\..\Cache\"));
        Assert.Equal(@"C:\", CleanupExclusionMatcher.NormalizeWindowsPath(@"c:/"));
        Assert.Equal(@"\\server\share\dir", CleanupExclusionMatcher.NormalizeWindowsPath(@"\\?\UNC\server\share\.\dir\"));
        Assert.Equal("", CleanupExclusionMatcher.NormalizeWindowsPath("bad\0path"));

        var rules = new List<CleanupExclusionEntry>
        {
            new("exact", CleanupExclusionKind.ExactPath, @"C:\Data\Keep.log"),
            new("prefix", CleanupExclusionKind.PrefixPath, @"C:\Temp\KeepDir"),
            new("ext", CleanupExclusionKind.Extension, "tmp"),
            new("rule", CleanupExclusionKind.RuleId, "dev.npm.cache"),
            new("glob-name", CleanupExclusionKind.GlobPattern, "*.bak?"),
            new("glob-deep", CleanupExclusionKind.GlobPattern, @"C:\Work\**\node_modules\**"),
            new("glob-zero", CleanupExclusionKind.GlobPattern, @"C:\Cache\**\*.bin"),
            new("disabled", CleanupExclusionKind.Extension, ".keepme", Enabled: false),
        };

        Assert.True(CleanupExclusionMatcher.IsExcluded(rules, @"c:/data/sub/../keep.log"));
        Assert.True(CleanupExclusionMatcher.IsExcluded(rules, @"C:\Temp\KeepDir"));
        Assert.True(CleanupExclusionMatcher.IsExcluded(rules, @"C:\Temp\KeepDir\nested\file.dat"));
        Assert.False(CleanupExclusionMatcher.IsExcluded(rules, @"C:\Temp\KeepDir2\file.dat"));
        Assert.True(CleanupExclusionMatcher.IsExcluded(rules, @"D:\Anywhere\foo.TMP"));
        Assert.True(CleanupExclusionMatcher.IsExcluded(rules, null, "DEV.NPM.CACHE"));
        Assert.False(CleanupExclusionMatcher.IsExcluded(rules, @"D:\file.keepme"));
        Assert.True(CleanupExclusionMatcher.IsExcluded(rules, @"C:\A\notes.bak1"));
        Assert.False(CleanupExclusionMatcher.IsExcluded(rules, @"C:\A\notes.bak"));
        Assert.True(CleanupExclusionMatcher.IsExcluded(rules, @"C:\Work\app\pkg\node_modules\x\y.js"));
        Assert.True(CleanupExclusionMatcher.IsExcluded(rules, @"C:\Cache\direct.bin"));
        Assert.True(CleanupExclusionMatcher.IsExcluded(rules, @"C:\Cache\a\b\nested.bin"));
        Assert.False(CleanupExclusionMatcher.IsExcluded(rules, @"C:\Other\direct.bin"));
    }

    [Fact]
    public async Task PnputilParser_And_EnumerateDriverStoreAsync_HandleFixturesAndErrors()
    {
        const string englishFixture = """
            Microsoft PnP Utility

            Published Name:     oem12.inf
            Original Name:      nvdisplay.inf
            Provider Name:      NVIDIA
            Class Name:         Display adapters
            Class GUID:         {4d36e968-e325-11ce-bfc1-08002be10318}
            Driver Version:     05/12/2026 32.0.15.9999
            Signer Name:        Microsoft Windows Hardware Compatibility Publisher

            Published Name:     oem42.inf
            Original Name:      netwtw6e.inf
            Provider Name:      Intel
            Class Name:         Network adapters
            Driver Version:     01/04/2026 23.100.0.1
            Signer Name:        Microsoft Windows Hardware Compatibility Publisher
            """;

        var parsedEn = ExtendedSystemEstimator.ParsePnputilEnumDrivers(englishFixture);
        Assert.Equal(2, parsedEn.Count);
        Assert.Equal("oem12.inf", parsedEn[0].PublishedName);
        Assert.Equal("nvdisplay.inf", parsedEn[0].OriginalName);
        Assert.Equal("NVIDIA", parsedEn[0].ProviderName);
        Assert.Equal("Display adapters", parsedEn[0].ClassName);
        Assert.Equal("{4d36e968-e325-11ce-bfc1-08002be10318}", parsedEn[0].ClassGuid);
        Assert.Equal("05/12/2026 32.0.15.9999", parsedEn[0].DriverVersion);
        Assert.Equal("Microsoft Windows Hardware Compatibility Publisher", parsedEn[0].SignerName);
        Assert.Equal("oem42.inf", parsedEn[1].PublishedName);
        Assert.Equal("Intel", parsedEn[1].ProviderName);

        const string zhFixture = """
            Microsoft PnP 工具

            发布名称:     oem7.inf
            原始名称:     audio.inf
            提供程序名称: Realtek
            类名:         声音、视频和游戏控制器
            驱动程序版本: 03/01/2026 6.0.9999.1
            签名者名称:   Microsoft Windows Hardware Compatibility Publisher
            """;

        var parsedZh = ExtendedSystemEstimator.ParsePnputilEnumDrivers(zhFixture);
        Assert.Single(parsedZh);
        Assert.Equal("oem7.inf", parsedZh[0].PublishedName);
        Assert.Equal("Realtek", parsedZh[0].ProviderName);

        Assert.Empty(ExtendedSystemEstimator.ParsePnputilEnumDrivers(""));
        Assert.Empty(ExtendedSystemEstimator.ParsePnputilEnumDrivers("Microsoft PnP Utility\r\n"));

        var okEstimator = new ExtendedSystemEstimator(
            new FileReader(),
            TimeProvider.System,
            _ => Task.FromResult((0, englishFixture, "")));
        var okEstimate = await okEstimator.EnumerateDriverStoreAsync(TestContext.Current.CancellationToken);
        Assert.True(okEstimate.Succeeded);
        Assert.Equal(2, okEstimate.Packages.Count);

        var failEstimator = new ExtendedSystemEstimator(
            new FileReader(),
            TimeProvider.System,
            _ => Task.FromResult((5, "", "Access denied")));
        var failEstimate = await failEstimator.EnumerateDriverStoreAsync(TestContext.Current.CancellationToken);
        Assert.False(failEstimate.Succeeded);
        Assert.Equal("Access denied", failEstimate.Error);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => okEstimator.EnumerateDriverStoreAsync(cts.Token));
    }

    [Fact]
    public void WindowsOldEstimator_BoundsWalkAndSkipsReparseAndCloudEntries()
    {
        var oldDir = Path.Combine(_tempDir.FullName, "Windows.old");
        var missingDir = Path.Combine(_tempDir.FullName, "DoesNotExist");
        Directory.CreateDirectory(Path.Combine(oldDir, "sub", "deep"));
        File.WriteAllBytes(Path.Combine(oldDir, "a.bin"), new byte[120]);
        File.WriteAllBytes(Path.Combine(oldDir, "sub", "b.bin"), new byte[80]);
        File.WriteAllBytes(Path.Combine(oldDir, "sub", "deep", "c.bin"), new byte[50]);

        var estimator = new ExtendedSystemEstimator(new FileReader());

        var missing = estimator.EstimateWindowsOld(missingDir, cancel: TestContext.Current.CancellationToken);
        Assert.False(missing.Exists);

        var full = estimator.EstimateWindowsOld(oldDir, maxEntries: 100, maxDepth: 10, cancel: TestContext.Current.CancellationToken);
        Assert.True(full.Exists);
        Assert.Equal(250, full.EstimatedBytes);
        Assert.Equal(3, full.EstimatedFiles);
        Assert.False(full.Truncated);

        var capped = estimator.EstimateWindowsOld(oldDir, maxEntries: 2, maxDepth: 10, cancel: TestContext.Current.CancellationToken);
        Assert.True(capped.Exists);
        Assert.True(capped.Truncated);

        var shallow = estimator.EstimateWindowsOld(oldDir, maxEntries: 100, maxDepth: 1, cancel: TestContext.Current.CancellationToken);
        Assert.True(shallow.Exists);
        Assert.True(shallow.Truncated);
        Assert.Equal(200, shallow.EstimatedBytes);
        Assert.Equal(2, shallow.EstimatedFiles);

        var fakeEstimator = new ExtendedSystemEstimator(new FakeSkipFileReader());
        var skipped = fakeEstimator.EstimateWindowsOld(@"X:\Windows.old", cancel: TestContext.Current.CancellationToken);
        Assert.True(skipped.Exists);
        Assert.Equal(1, skipped.EstimatedFiles);
        Assert.Equal(42, skipped.EstimatedBytes);
        Assert.Equal(2, skipped.SkippedEntries);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => estimator.EstimateWindowsOld(oldDir, cancel: cts.Token));
    }

    [Fact]
    public void SendToQuarantine_MovesReversiblyAndProtectsInvalidOrSystemItems()
    {
        var sendToDir = Path.Combine(_tempDir.FullName, "SendTo");
        var quarantineDir = Path.Combine(_tempDir.FullName, "Quarantine");
        var backupPath = Path.Combine(_tempDir.FullName, "win11-backup.json");
        Directory.CreateDirectory(sendToDir);

        var desktopIni = Path.Combine(sendToDir, "desktop.ini");
        var sampleLnk = Path.Combine(sendToDir, "MyTool.lnk");
        File.WriteAllText(desktopIni, "[LocalizedFileNames]");
        File.WriteAllText(sampleLnk, "shortcut-bytes");

        var mgr = new ContextMenuExtendedManager(backupPath, sendToDir, quarantineDir, TimeProvider.System, new FakeWin11Registry());

        var items = mgr.ListSendToItems();
        Assert.Equal(2, items.Count);
        Assert.Contains(items, i => i.FileName == "desktop.ini" && i.IsProtected);
        Assert.Contains(items, i => i.FileName == "MyTool.lnk" && !i.IsProtected);

        // Protected and traversal names refused
        Assert.False(mgr.QuarantineSendToItem("desktop.ini").Succeeded);
        Assert.False(mgr.QuarantineSendToItem(@"..\secret.txt").Succeeded);
        Assert.False(mgr.QuarantineSendToItem(@"sub\tool.lnk").Succeeded);

        // Quarantine moves file without hard-deleting
        var q = mgr.QuarantineSendToItem("MyTool.lnk");
        Assert.True(q.Succeeded, q.Detail);
        Assert.NotNull(q.EntryId);
        Assert.False(File.Exists(sampleLnk));
        var quarantined = mgr.ListSendToQuarantine();
        Assert.Single(quarantined);
        Assert.True(File.Exists(quarantined[0].QuarantinedPath));

        // Refuse overwrite if file reappeared at destination
        File.WriteAllText(sampleLnk, "existing");
        Assert.False(mgr.RestoreSendToItem(q.EntryId).Succeeded);
        File.Delete(sampleLnk);

        // Restore brings original file back and clears manifest
        var r = mgr.RestoreSendToItem(q.EntryId);
        Assert.True(r.Succeeded, r.Detail);
        Assert.True(File.Exists(sampleLnk));
        Assert.Equal("shortcut-bytes", File.ReadAllText(sampleLnk));
        Assert.Empty(mgr.ListSendToQuarantine());
    }

    [Fact]
    public void Win11ContextMenuStyle_BacksUpBeforeWriteAndRestoresWithoutTouchingHostRegistry()
    {
        var backupPath = Path.Combine(_tempDir.FullName, "win11-menu-backup.json");
        var fakeReg = new FakeWin11Registry(clsidExists: false, inprocExists: false, defaultValue: null);
        var mgr = new ContextMenuExtendedManager(
            backupPath,
            Path.Combine(_tempDir.FullName, "s"),
            Path.Combine(_tempDir.FullName, "q"),
            TimeProvider.System,
            fakeReg);

        Assert.Equal(Win11ContextMenuStyle.Modern, mgr.ReadWin11ContextMenuStyle());

        var setClassic = mgr.SetWin11ContextMenuStyle(Win11ContextMenuStyle.Classic);
        Assert.True(setClassic.Succeeded);
        Assert.Equal(Win11ContextMenuStyle.Classic, setClassic.Style);
        Assert.True(File.Exists(backupPath));

        var restored = mgr.RestoreWin11ContextMenuStyle();
        Assert.True(restored.Succeeded);
        Assert.Equal(Win11ContextMenuStyle.Modern, restored.Style);
        Assert.False(File.Exists(backupPath));
    }

    [Fact]
    public void ShellExPolicy_ProtectsCoreClsidsAndSystemPaths()
    {
        Assert.True(ShellExPolicy.IsProtectedClsid("{d969a300-e7ff-11d0-a93b-00a0c90f2719}"));
        Assert.True(ShellExPolicy.IsProtectedClsid("09A47860-11B0-4DA5-AFA5-26D86198A780"));
        Assert.True(ShellExPolicy.EvaluateProtection("", "Unknown", null).IsProtected);
        Assert.True(ShellExPolicy.EvaluateProtection("not-a-guid", "Unknown", null).IsProtected);

        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var sysDll = Path.Combine(winDir, "System32", "shell32.dll");
        var sysCheck = ShellExPolicy.EvaluateProtection("{11111111-2222-3333-4444-555555555555}", "MyHandler", sysDll);
        Assert.True(sysCheck.IsProtected);
        Assert.Equal("system_binary", sysCheck.Reason);

        var thirdParty = ShellExPolicy.EvaluateProtection(
            "{11111111-2222-3333-4444-555555555555}",
            "ThirdPartyCtx",
            @"C:\Program Files\ThirdParty\ctx.dll");
        Assert.False(thirdParty.IsProtected);
        Assert.Null(thirdParty.Reason);
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    [InlineData("Shell_TrayWnd")]
    [InlineData("Shell_SecondaryTrayWnd")]
    public void WindowPickerPolicy_RefusesShellAndDesktopClasses(string windowClass)
    {
        var info = new PickedWindowInfo(0x1234, 5000, "explorer.exe", @"C:\Windows\explorer.exe", "", windowClass, new(0, 0, 1920, 1080));
        var decision = WindowPickerPolicy.Evaluate(info, currentPid: 9999);
        Assert.False(decision.Allowed);
        Assert.Equal(WindowPickerRefusalReason.ProtectedWindowClass, decision.Reason);
    }

    [Theory]
    [InlineData("csrss.exe")]
    [InlineData("lsass.exe")]
    [InlineData("winlogon")]
    [InlineData("services.exe")]
    [InlineData("smss.exe")]
    [InlineData("dwm.exe")]
    [InlineData("svchost.exe")]
    [InlineData("wininit.exe")]
    [InlineData("System")]
    public void WindowPickerPolicy_RefusesCriticalSystemProcesses(string processName)
    {
        var info = new PickedWindowInfo(0x1234, 5000, processName, "", "Title", "CustomClass", new(10, 10, 300, 200));
        var decision = WindowPickerPolicy.Evaluate(info, currentPid: 9999);
        Assert.False(decision.Allowed);
        Assert.Equal(WindowPickerRefusalReason.CriticalSystemProcess, decision.Reason);
    }

    [Fact]
    public void WindowPickerPolicy_RefusesInvalidSelfAndAncestor_AllowsNormalApp()
    {
        var rect = new WindowRect(100, 100, 500, 400);
        Assert.Equal(
            WindowPickerRefusalReason.InvalidHandle,
            WindowPickerPolicy.Evaluate(new(0, 5000, "app.exe", @"C:\Apps\app.exe", "App", "AppWnd", rect), 9999).Reason);
        Assert.Equal(
            WindowPickerRefusalReason.InvalidPid,
            WindowPickerPolicy.Evaluate(new(0x100, 4, "app.exe", "", "App", "AppWnd", rect), 9999).Reason);
        Assert.Equal(
            WindowPickerRefusalReason.SelfProcess,
            WindowPickerPolicy.Evaluate(new(0x100, 9999, "openPCManager.exe", "", "Self", "WpfWnd", rect), 9999).Reason);
        Assert.Equal(
            WindowPickerRefusalReason.AncestorProcess,
            WindowPickerPolicy.Evaluate(new(0x100, 4321, "cmd.exe", "", "Host", "Console", rect), 9999, new HashSet<int> { 4321 }).Reason);

        var allowed = WindowPickerPolicy.Evaluate(
            new(0x200, 6789, "promo.exe", @"C:\Program Files\Demo\promo.exe", "News", "PromoWnd", rect),
            currentPid: 9999,
            ancestorPids: new HashSet<int> { 4321 });
        Assert.True(allowed.Allowed);
        Assert.Equal(WindowPickerRefusalReason.None, allowed.Reason);
    }

    private sealed class FakeSkipFileReader : IFileReader
    {
        public RootState Probe(string directory) => RootState.Directory;

        public IReadOnlyList<DirectoryEntry> List(string directory) =>
        [
            new("junction", EntryKind.ReparsePoint, DateTime.UtcNow),
            new("cloud.bin", EntryKind.CloudOnly, DateTime.UtcNow),
            new("real.bin", EntryKind.File, DateTime.UtcNow),
        ];

        public FileFacts Identify(string file) =>
            new(new FileIdentity(1, 0, 1), 42, DateTime.UtcNow, 1);
    }

    private sealed class FakeWin11Registry(bool clsidExists = false, bool inprocExists = false, string? defaultValue = null)
        : ContextMenuExtendedManager.IWin11MenuRegistry
    {
        private bool _clsidExists = clsidExists;
        private bool _inprocExists = inprocExists;
        private string? _defaultValue = defaultValue;

        public (bool ClsidExists, bool InprocExists, string? DefaultValue) ReadState() =>
            (_clsidExists, _inprocExists, _defaultValue);

        public void SetClassic()
        {
            _clsidExists = true;
            _inprocExists = true;
            _defaultValue = "";
        }

        public void SetModern()
        {
            _clsidExists = false;
            _inprocExists = false;
            _defaultValue = null;
        }

        public void Restore(Win11ContextMenuBackup backup)
        {
            _clsidExists = backup.Existed;
            _inprocExists = backup.HadInprocServer32Key;
            _defaultValue = backup.PriorDefaultValue;
        }
    }
}
