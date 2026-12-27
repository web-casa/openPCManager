using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class StageM5Tests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-m5-");

    public void Dispose()
    {
        if (_root.Exists)
        {
            _root.Delete(recursive: true);
        }
    }

    private sealed class FakeClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class FakeAppReader(List<InstalledSoftware> apps) : IInstalledAppReader
    {
        public List<InstalledSoftware> Apps { get; } = apps;
        public bool ShouldThrow { get; set; }
        public IReadOnlyList<InstalledSoftware> ListAll() =>
            ShouldThrow ? throw new IOException("Registry read failed") : Apps.ToList();
    }

    private sealed class FakeLeftoverReader(List<LeftoverItem> items) : ILeftoverReader
    {
        public List<LeftoverItem> Items { get; } = items;
        public IReadOnlyList<LeftoverItem> ListAll() => Items.ToList();
    }

    private sealed class FakeContextMenuReader(List<ContextMenuEntry> entries) : IContextMenuReader
    {
        public List<ContextMenuEntry> Entries { get; } = entries;
        public IReadOnlyList<ContextMenuEntry> ListAll(Func<string, bool> hasUserBackup, Func<string, bool> hasMachineBackup) =>
            Entries.ToList();
    }

    private sealed class FakeStartupReader(List<StartupEntry> entries) : IStartupReader
    {
        public List<StartupEntry> Entries { get; } = entries;
        public IReadOnlyList<StartupEntry> ListAll() => Entries.ToList();
    }

    private sealed class MemoryUserLeftoverWriter(FakeLeftoverReader reader) : IUserLeftoverWriter
    {
        private readonly Dictionary<string, RegistryKeySnapshot> _keys = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RegistryValueSnapshot> _values = new(StringComparer.OrdinalIgnoreCase);
        public int RemovedCount { get; private set; }

        public void SeedRunValue(string subKey, string name, string command)
        {
            var data = System.Text.Encoding.Unicode.GetBytes(command + "\0");
            _values[$"{subKey}|{name}"] = new RegistryValueSnapshot(name, "String", Convert.ToBase64String(data));
        }

        public TargetCheckOutcome VerifyTargetStillMissing(LeftoverItem item) => TargetCheckOutcome.ConfirmedMissing;

        public bool TrySnapshotKey(string subKey, out RegistryKeySnapshot? snapshot) =>
            _keys.TryGetValue(subKey, out snapshot);

        public bool TrySnapshotRunValue(string subKey, string valueName, out RegistryValueSnapshot? snapshot) =>
            _values.TryGetValue($"{subKey}|{valueName}", out snapshot);

        public bool KeyExists(string subKey) => _keys.ContainsKey(subKey);
        public bool RunValueExists(string subKey, string valueName) => _values.ContainsKey($"{subKey}|{valueName}");

        public void DeleteKeyTree(string subKey)
        {
            _keys.Remove(subKey);
            RemovedCount++;
            reader.Items.RemoveAll(i => i.RegistrySubKey.Equals(subKey, StringComparison.OrdinalIgnoreCase));
        }

        public void DeleteRunValue(string subKey, string valueName)
        {
            _values.Remove($"{subKey}|{valueName}");
            RemovedCount++;
            reader.Items.RemoveAll(i =>
                i.RegistrySubKey.Equals(subKey, StringComparison.OrdinalIgnoreCase)
                && string.Equals(i.ValueName, valueName, StringComparison.OrdinalIgnoreCase));
        }

        public void RestoreKey(string subKey, RegistryKeySnapshot snapshot) => _keys[subKey] = snapshot;
        public void RestoreRunValue(string subKey, RegistryValueSnapshot snapshot) => _values[$"{subKey}|{snapshot.Name}"] = snapshot;
    }

    private sealed class FakeFileReader(
        Dictionary<string, List<DirectoryEntry>> dirs,
        Dictionary<string, FileFacts> files,
        RootState rootState = RootState.Directory) : IFileReader
    {
        public RootState Probe(string directory) => dirs.ContainsKey(directory) ? rootState : RootState.Missing;

        public IReadOnlyList<DirectoryEntry> List(string directory) =>
            dirs.TryGetValue(directory, out var list) ? list : [];

        public FileFacts Identify(string file) =>
            files.TryGetValue(file, out var facts) ? facts : throw new FileNotFoundException(file);
    }

    private static ProtectedFolderSet TestProtectedFolders() => new(
        exactBlockedRoots:
        [
            @"C:\Program Files",
            @"C:\Program Files (x86)",
            @"C:\Users\alice",
            @"C:\Users\alice\AppData\Local",
            @"C:\Users\alice\AppData\Local\Programs",
            @"C:\Users\alice\AppData\Roaming",
        ],
        subtreeBlockedRoots:
        [
            @"C:\Windows",
            @"C:\Program Files\WindowsApps",
            @"C:\Users\alice\Documents",
            @"C:\Users\alice\AppData\Local\Temp",
            @"C:\Users\alice\AppData\Local\openPCManager",
        ]);

    private static InstalledSoftware DesktopApp(
        string keyName,
        string name,
        string? installLocation = @"C:\Program Files\AcmeApp",
        string? uninstallCmd = @"""C:\Program Files\AcmeApp\uninstall.exe""",
        long bytes = 50_000_000,
        DateTimeOffset? installedOn = null,
        string publisher = "Acme Corp",
        string version = "1.2.3") =>
        new(
            UninstallPolicy.MakeId(AppRegistryScope.LocalMachine64, keyName),
            name, publisher, version, AppInstallKind.Desktop, AppRegistryScope.LocalMachine64,
            bytes, installedOn, installLocation, uninstallCmd, PackageFullName: null, IsProtected: false,
            RegistryKeyName: keyName);

    private static InstalledSoftware StoreApp(string pkgFullName, string name, string publisher = "Contoso") =>
        new(
            UninstallPolicy.MakeId(AppRegistryScope.StoreCurrentUser, pkgFullName),
            name, publisher, "2.0.0.0", AppInstallKind.Store, AppRegistryScope.StoreCurrentUser,
            EstimatedBytes: 0, InstalledOn: null,
            InstallLocation: $@"C:\Program Files\WindowsApps\{pkgFullName}",
            UninstallCommand: null, PackageFullName: pkgFullName, IsProtected: false,
            RegistryKeyName: pkgFullName);

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\MyApp")]
    [InlineData(@"\\server\share\AcmeApp")]
    [InlineData(@"C:\Program Files\..\Windows\System32")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files (x86)")]
    [InlineData(@"C:\Users\alice")]
    [InlineData(@"C:\Users\alice\AppData\Local\Programs")]
    [InlineData(@"C:\Windows\System32\AcmeApp")]
    [InlineData(@"C:\Program Files\WindowsApps\Contoso.App_1.0_x64__abc")]
    [InlineData(@"C:\Users\alice\Documents\AcmeApp")]
    [InlineData(@"C:\Users\alice\AppData\Local\Temp\AcmeApp")]
    [InlineData(@"C:\Users\alice\AppData\Local\openPCManager\cache")]
    public void Policy_RejectsUnsafeOrProtectedFolders(string path)
    {
        var protectedSet = TestProtectedFolders();
        Assert.False(UninstallDiffPolicy.IsSafeOrphanFolderCandidate(path, "app-0000000000000001", [], protectedSet));
    }

    [Theory]
    [InlineData(@"C:\Program Files\AcmeApp")]
    [InlineData(@"C:\Users\alice\AppData\Local\Programs\AcmeApp")]
    public void Policy_AcceptsDedicatedAppFolder(string path)
    {
        var protectedSet = TestProtectedFolders();
        Assert.True(UninstallDiffPolicy.IsSafeOrphanFolderCandidate(path, "app-0000000000000001", [], protectedSet));
    }

    [Fact]
    public void Policy_RejectsFolderSharedWithOtherInstalledApp()
    {
        var protectedSet = TestProtectedFolders();
        var other = DesktopApp("OtherTool", "Other Tool", installLocation: @"C:\Program Files\AcmeSuite\Other");
        Assert.False(UninstallDiffPolicy.IsSafeOrphanFolderCandidate(@"C:\Program Files\AcmeSuite", "app-target", [other], protectedSet));
        Assert.False(UninstallDiffPolicy.IsSafeOrphanFolderCandidate(@"C:\Program Files\AcmeSuite\Other", "app-target", [other], protectedSet));
        Assert.False(UninstallDiffPolicy.IsSafeOrphanFolderCandidate(@"C:\Program Files\AcmeSuite\Other\Sub", "app-target", [other], protectedSet));
        Assert.True(UninstallDiffPolicy.IsSafeOrphanFolderCandidate(@"C:\Program Files\AcmeSuite\RemovedApp", "app-target", [other], protectedSet));
    }

    [Fact]
    public void Policy_InfersFolderFromDesktopCommand_AndRejectsShellHostsAndMsiExec()
    {
        Assert.True(UninstallDiffPolicy.TryInferAppFolderFromCommand(
            @"""C:\Program Files\AcmeApp\unins000.exe"" /VERYSILENT",
            s => s,
            out var folder));
        Assert.Equal(@"C:\Program Files\AcmeApp", folder);

        Assert.True(UninstallDiffPolicy.TryInferAppFolderFromCommand(
            @"C:\Program Files\Beta App\uninstall.exe --gui",
            s => s,
            out var unquotedFolder));
        Assert.Equal(@"C:\Program Files\Beta App", unquotedFolder);

        Assert.False(UninstallDiffPolicy.TryInferAppFolderFromCommand(@"msiexec.exe /X{11111111-1111-1111-1111-111111111111}", s => s, out _));
        Assert.False(UninstallDiffPolicy.TryInferAppFolderFromCommand(@"""C:\Windows\System32\cmd.exe"" /c del foo", s => s, out _));
        Assert.False(UninstallDiffPolicy.TryInferAppFolderFromCommand(@"""C:\Windows\System32\powershell.exe"" -File x.ps1", s => s, out _));
        Assert.False(UninstallDiffPolicy.TryInferAppFolderFromCommand(@"""%UNKNOWN%\AcmeApp\uninstall.exe""", s => s, out _));
    }

    [Fact]
    public void DiffEngine_WhenAppStillInstalled_DoesNotFlagOrphanFoldersOrRelatedEntries()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero));
        var app = DesktopApp("AcmeApp", "Acme App");
        var appReader = new FakeAppReader([app]);
        var leftoverReader = new FakeLeftoverReader([]);
        var cmReader = new FakeContextMenuReader(
        [
            new(ContextMenuPolicy.MakeId(ContextMenuScope.CurrentUser, @"Software\Classes\*\shell\Acme"), "Open with Acme", "Acme",
                ContextMenuLocation.File, ContextMenuScope.CurrentUser, @"Software\Classes\*\shell\Acme",
                @"""C:\Program Files\AcmeApp\acme.exe"" ""%1""", false, false, false),
        ]);
        var fileReader = new FakeFileReader(
            new() { [@"C:\Program Files\AcmeApp"] = [new("acme.exe", EntryKind.File, DateTime.UtcNow)] },
            new() { [@"C:\Program Files\AcmeApp\acme.exe"] = new(new FileIdentity(1, 0, 1), 4096, DateTime.UtcNow, 1) });

        var engine = new UninstallDiffEngine(appReader, leftoverReader, cmReader, null, fileReader, _ => false, clock, TestProtectedFolders());
        var pre = engine.CapturePreSnapshot(app);
        var report = engine.Compare(pre, TestContext.Current.CancellationToken);

        Assert.False(report.AppRemovedFromInventory);
        Assert.Empty(report.OrphanFolders);
        Assert.Empty(report.RelatedEntries);
    }

    [Fact]
    public void DiffEngine_WhenAppReaderThrows_FailsClosedAsStillInstalled()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero));
        var app = DesktopApp("AcmeApp", "Acme App");
        var appReader = new FakeAppReader([app]);
        var fileReader = new FakeFileReader(new(), new());
        var engine = new UninstallDiffEngine(appReader, null, null, null, fileReader, _ => false, clock, TestProtectedFolders());
        var pre = engine.CapturePreSnapshot(app);

        appReader.ShouldThrow = true;
        var report = engine.Compare(pre, TestContext.Current.CancellationToken);

        Assert.False(report.AppRemovedFromInventory);
        Assert.Empty(report.NewBrokenLeftovers);
        Assert.Empty(report.OrphanFolders);
    }

    [Fact]
    public void DiffEngine_IsolatesNewLeftovers_SeparatesUserAndMachine_AndFindsRelatedEntries()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero));
        var app = DesktopApp("AcmeApp", "Acme App");
        var preExisting = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.StartupRunCurrentUser, @"HKCU\Run", "OldApp"),
            "OldApp", LeftoverKind.StartupRunCurrentUser, LeftoverScope.CurrentUser, false,
            @"HKCU\Run", @"C:\Apps\OldApp\old.exe", "missing", "HKCU",
            @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName: "OldApp");
        var newUserLeftover = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.StartupRunCurrentUser, @"HKCU\Run", "AcmeTray"),
            "AcmeTray", LeftoverKind.StartupRunCurrentUser, LeftoverScope.CurrentUser, false,
            @"HKCU\Run", @"C:\Program Files\AcmeApp\tray.exe", "missing", "HKCU",
            @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName: "AcmeTray");
        var newMachineLeftover = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.BrokenService, "SCM", "AcmeSvc"),
            "AcmeSvc", LeftoverKind.BrokenService, LeftoverScope.Machine, true,
            @"HKLM\SYSTEM\CurrentControlSet\Services\AcmeSvc", @"C:\Program Files\AcmeApp\svc.exe", "missing", "HKLM",
            @"SYSTEM\CurrentControlSet\Services\AcmeSvc", ServiceName: "AcmeSvc");

        var appReader = new FakeAppReader([app]);
        var leftoverReader = new FakeLeftoverReader([preExisting]);
        var cmReader = new FakeContextMenuReader(
        [
            new(ContextMenuPolicy.MakeId(ContextMenuScope.CurrentUser, @"Software\Classes\*\shell\Acme"), "Scan with Acme", "Acme",
                ContextMenuLocation.File, ContextMenuScope.CurrentUser, @"Software\Classes\*\shell\Acme",
                @"""C:\Program Files\AcmeApp\acme.exe"" ""%1""", false, false, false),
        ]);
        var startupReader = new FakeStartupReader(
        [
            new(StartupPolicy.MakeId(StartupSourceKind.RegistryCurrentUserRun, @"HKCU\Run", "AcmeHelper"), "AcmeHelper",
                @"""C:\Program Files\AcmeApp\helper.exe""", StartupSourceKind.RegistryCurrentUserRun, StartupScope.CurrentUser,
                StartupEntryState.Enabled, IsProtected: false, RequiresElevation: false, @"HKCU\Run", "AcmeHelper"),
        ]);
        var fileReader = new FakeFileReader(new(), new());

        var engine = new UninstallDiffEngine(appReader, leftoverReader, cmReader, startupReader, fileReader, _ => false, clock, TestProtectedFolders());
        var pre = engine.CapturePreSnapshot(app);

        // Simulate uninstall completing.
        appReader.Apps.Clear();
        leftoverReader.Items.Add(newUserLeftover);
        leftoverReader.Items.Add(newMachineLeftover);

        var report = engine.Compare(pre, TestContext.Current.CancellationToken);

        Assert.True(report.AppRemovedFromInventory);
        Assert.Equal(2, report.NewBrokenLeftovers.Count);
        Assert.Single(report.RemovableUserLeftovers);
        Assert.Equal(newUserLeftover.Id, report.RemovableUserLeftovers[0].Id);
        Assert.Single(report.ElevatedOrReadOnlyLeftovers);
        Assert.Equal(newMachineLeftover.Id, report.ElevatedOrReadOnlyLeftovers[0].Id);
        Assert.Equal(2, report.RelatedEntries.Count);
        Assert.Contains(report.RelatedEntries, r => r.Kind == RelatedEntryKind.ContextMenu);
        Assert.Contains(report.RelatedEntries, r => r.Kind == RelatedEntryKind.Startup);
    }

    [Fact]
    public void DiffEngine_MeasuresRealOrphanFolder_DeduplicatesAndCapsEntries()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero));
        var appDir = Directory.CreateDirectory(Path.Combine(_root.FullName, "Apps", "AcmeApp")).FullName;
        var subDir = Directory.CreateDirectory(Path.Combine(appDir, "data")).FullName;
        File.WriteAllBytes(Path.Combine(appDir, "a.bin"), new byte[1200]);
        File.WriteAllBytes(Path.Combine(subDir, "b.bin"), new byte[800]);

        var protectedSet = new ProtectedFolderSet(
            exactBlockedRoots: [Path.Combine(_root.FullName, "Apps")],
            subtreeBlockedRoots: []);
        var app = DesktopApp("AcmeApp", "Acme App", installLocation: appDir);
        var appReader = new FakeAppReader([app]);
        var engine = new UninstallDiffEngine(appReader, null, null, null, new FileReader(), _ => false, clock, protectedSet);
        var pre = engine.CapturePreSnapshot(app);
        appReader.Apps.Clear();

        var report = engine.Compare(pre, TestContext.Current.CancellationToken);
        var orphan = Assert.Single(report.OrphanFolders);
        Assert.Equal(appDir, orphan.Path);
        Assert.Equal(2000, orphan.Bytes);
        Assert.Equal(2, orphan.FileCount);
        Assert.Equal(1, orphan.DirectoryCount);
        Assert.False(orphan.Truncated);

        // Verify cap works.
        var cappedEngine = new UninstallDiffEngine(appReader, null, null, null, new FileReader(), _ => false, clock, protectedSet, maxOrphanScanEntries: 2);
        var cappedReport = cappedEngine.Compare(pre, TestContext.Current.CancellationToken);
        Assert.True(Assert.Single(cappedReport.OrphanFolders).Truncated);
    }

    [Fact]
    public void DiffEngine_RejectsReparsePointOrphanFolder_AndNeverFlagsStorePackageFolder()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero));
        var app = DesktopApp("AcmeApp", "Acme App");
        var store = StoreApp("Contoso.Reader_1.2.0.0_x64__8wekyb3d8bbwe", "Contoso Reader");
        var appReader = new FakeAppReader([app, store]);
        var fileReader = new FakeFileReader(
            new() { [@"C:\Program Files\AcmeApp"] = [new("x.bin", EntryKind.File, DateTime.UtcNow)] },
            new() { [@"C:\Program Files\AcmeApp\x.bin"] = new(new FileIdentity(1, 0, 1), 100, DateTime.UtcNow, 1) });

        var engine = new UninstallDiffEngine(appReader, null, null, null, fileReader, _ => true, clock, TestProtectedFolders());
        var preDesktop = engine.CapturePreSnapshot(app);
        var preStore = engine.CapturePreSnapshot(store);
        appReader.Apps.Clear();

        Assert.Empty(engine.Compare(preDesktop, TestContext.Current.CancellationToken).OrphanFolders);
        Assert.Empty(preStore.CandidateFolders);
        Assert.Empty(engine.Compare(preStore, TestContext.Current.CancellationToken).OrphanFolders);
    }

    [Fact]
    public async Task UninstallViewModel_FilterSortExpand_AndApprovedDiffCleanupFlow()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var acme = DesktopApp("AcmeApp", "Acme Studio", bytes: 100_000, installedOn: new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero), publisher: "Acme Inc", version: "3.1");
        var beta = DesktopApp("BetaApp", "Beta Tool", bytes: 500_000, installedOn: new DateTimeOffset(2026, 6, 20, 0, 0, 0, TimeSpan.Zero), publisher: "Beta LLC", version: "2.0");
        var store = StoreApp("Contoso.Notes_1.0.0.0_x64__8wekyb3d8bbwe", "Contoso Notes", publisher: "Contoso");

        var appReader = new FakeAppReader([acme, beta, store]);
        var leftoverReader = new FakeLeftoverReader([]);
        var writer = new MemoryUserLeftoverWriter(leftoverReader);
        var backups = new LeftoverBackupStore(Path.Combine(_root.FullName, "leftover-backups"), clock);
        var leftoverEngine = new LeftoverEngine(leftoverReader, writer, backups, clock);
        var diffEngine = new UninstallDiffEngine(
            appReader, leftoverReader, null, null, new FakeFileReader(new(), new()), _ => false, clock, TestProtectedFolders());

        var overlay = new OverlayViewModel(maxExecutableRisk: Risk.Low, isTestRoot: false);
        var vm = new UninstallViewModel(
            overlay,
            isElevated: false,
            reader: appReader,
            executeUninstall: (approved, _) =>
            {
                if (approved.AppId == store.Id)
                {
                    appReader.Apps.RemoveAll(a => a.Id == store.Id);
                    return new(approved.AppId, approved.AppName, UninstallStatus.Completed);
                }

                // Simulate desktop launch returning while user finishes uninstaller.
                return new(approved.AppId, approved.AppName, UninstallStatus.Launched);
            },
            diffEngine: diffEngine,
            executeLeftoverRemove: (approved, cancel) => leftoverEngine.RemoveApproved(approved, cancel));

        // Sort checks.
        Assert.Equal("Beta Tool", vm.Shown[0].Name);
        vm.SelectedSortOrder = UninstallSortOrder.NameAsc;
        Assert.Equal("Acme Studio", vm.Shown[0].Name);
        vm.SelectedSortOrder = UninstallSortOrder.InstallDateDesc;
        Assert.Equal("Beta Tool", vm.Shown[0].Name);

        // Kind filter & search across publisher/version.
        vm.SelectedKindFilter = UninstallKindFilter.Store;
        Assert.Single(vm.Shown);
        Assert.Equal("Contoso Notes", vm.Shown[0].Name);
        vm.SelectedKindFilter = UninstallKindFilter.All;
        vm.Search = "3.1";
        Assert.Single(vm.Shown);
        Assert.Equal("Acme Studio", vm.Shown[0].Name);

        // Expand details toggle.
        var row = vm.Shown[0];
        Assert.False(row.IsExpanded);
        vm.ToggleDetailsCommand.Execute(row);
        Assert.True(row.IsExpanded);

        // Cancel uninstall -> diff panel must NOT open.
        await vm.UninstallCommand.ExecuteAsync(row);
        Assert.True(overlay.IsOpen);
        overlay.CloseCommand.Execute(null);
        Assert.False(vm.HasDiffSession);

        // Approve desktop uninstall -> diff panel enters waiting state.
        await vm.UninstallCommand.ExecuteAsync(row);
        await overlay.ConfirmCommand.ExecuteAsync(null);
        overlay.CloseCommand.Execute(null);
        Assert.True(vm.HasDiffSession);
        Assert.True(vm.IsDiffWaiting);

        // Simulate uninstaller finishing and leaving one broken HKCU Run entry.
        var brokenRun = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.StartupRunCurrentUser, @"HKCU\Run", "AcmeBg"),
            "AcmeBg", LeftoverKind.StartupRunCurrentUser, LeftoverScope.CurrentUser, false,
            @"HKCU\Run", @"C:\Program Files\AcmeApp\bg.exe", "missing", "HKCU",
            @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName: "AcmeBg");
        appReader.Apps.RemoveAll(a => a.Id == acme.Id);
        leftoverReader.Items.Add(brokenRun);
        writer.SeedRunValue(brokenRun.RegistrySubKey, brokenRun.ValueName!, brokenRun.MissingTarget);

        await vm.ScanDiffCommand.ExecuteAsync(null);
        Assert.True(vm.HasDiffFindings);
        Assert.Single(vm.DiffUserLeftovers);

        // Approve leftover cleanup via OverlayViewModel -> ApprovalGate -> LeftoverEngine.
        vm.CleanDiffUserLeftoversCommand.Execute(null);
        Assert.True(overlay.IsOpen);
        await overlay.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal(1, writer.RemovedCount);

        // Allow follow-up diff rescan to settle.
        for (var i = 0; i < 50 && vm.IsDiffScanning; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.True(vm.IsDiffClean);
        Assert.Empty(vm.DiffUserLeftovers);

        // Store uninstall (Completed) automatically starts diff scan.
        vm.DismissDiffCommand.Execute(null);
        vm.Search = "";
        var storeRow = vm.Shown.Single(r => r.IsStore);
        await vm.UninstallCommand.ExecuteAsync(storeRow);
        await overlay.ConfirmCommand.ExecuteAsync(null);
        for (var i = 0; i < 50 && (vm.IsDiffScanning || !vm.HasDiffReport); i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.True(vm.HasDiffSession);
        Assert.True(vm.IsDiffClean);
    }

    [Fact]
    public void Policy_RejectsDriveRoot_And_OtherAppInferredFolder()
    {
        Assert.False(UninstallDiffPolicy.TryNormalizeAbsolutePath(@"C:\", out _));
        var other = DesktopApp(
            "OtherSuiteTool", "Other Suite Tool",
            installLocation: null,
            uninstallCmd: @"""C:\Program Files\AcmeSuite\Other\uninstall.exe""");
        var protectedSet = TestProtectedFolders();
        Assert.False(UninstallDiffPolicy.IsSafeOrphanFolderCandidate(
            @"C:\Program Files\AcmeSuite", "app-target", [other], protectedSet, s => s));
        Assert.False(UninstallDiffPolicy.IsSafeOrphanFolderCandidate(
            @"C:\Program Files\AcmeSuite\Other", "app-target", [other], protectedSet, s => s));
    }

    [Fact]
    public void DiffEngine_SeparatesUnattributedLeftovers_And_RejectsUnreliableBaseline()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var app = DesktopApp("AcmeApp", "Acme Studio");
        var appReader = new FakeAppReader([app]);
        var leftoverReader = new FakeLeftoverReader([]);
        var engine = new UninstallDiffEngine(appReader, leftoverReader, null, null, new FakeFileReader(new(), new()), _ => false, clock, TestProtectedFolders());
        var pre = engine.CapturePreSnapshot(app);

        var unrelated = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.StartupRunCurrentUser, @"HKCU\Run", "RandomTool"),
            "RandomTool", LeftoverKind.StartupRunCurrentUser, LeftoverScope.CurrentUser, false,
            @"HKCU\Run", @"C:\Other\RandomTool\run.exe", "missing", "HKCU",
            @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName: "RandomTool");
        var acmeLeftover = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.StartupRunCurrentUser, @"HKCU\Run", "AcmeTray"),
            "AcmeTray", LeftoverKind.StartupRunCurrentUser, LeftoverScope.CurrentUser, false,
            @"HKCU\Run", @"C:\Program Files\AcmeApp\tray.exe", "missing", "HKCU",
            @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName: "AcmeTray");

        appReader.Apps.Clear();
        leftoverReader.Items.Add(unrelated);
        leftoverReader.Items.Add(acmeLeftover);

        var report = engine.Compare(pre, TestContext.Current.CancellationToken);
        Assert.Single(report.NewBrokenLeftovers);
        Assert.Equal(acmeLeftover.Id, report.NewBrokenLeftovers[0].Id);
        Assert.Single(report.RemovableUserLeftovers);
        Assert.Single(report.UnattributedItems);
        Assert.Equal(unrelated.Id, report.UnattributedItems[0].Id);

        // Unreliable baseline refuses diff & cleanup.
        var badPre = pre with { LeftoverBaselineReliable = false };
        var badReport = engine.Compare(badPre, TestContext.Current.CancellationToken);
        Assert.False(badReport.LeftoverDiffReliable);
        Assert.Empty(badReport.NewBrokenLeftovers);
        Assert.Empty(badReport.RemovableUserLeftovers);
    }
}
