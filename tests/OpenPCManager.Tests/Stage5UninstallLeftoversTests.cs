using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Uninstall;
using Xunit;

namespace OpenPCManager.Tests;

/// <summary>
/// Stage 5 Milestone 1 unit tests covering Uninstall command safety/engine, Leftover detection,
/// normal-software false-positive corpus, backup-before-delete & restore round-trip, and ViewModels.
/// Strictly uses in-memory fakes and throwaway temp folders: ZERO writes to host registry/services.
/// </summary>
public sealed class Stage5UninstallLeftoversTests
{
    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeAppReader(List<InstalledSoftware> apps) : IInstalledAppReader
    {
        public IReadOnlyList<InstalledSoftware> ListAll() => apps;
    }

    private sealed class FakeUninstallLauncher : IUninstallLauncher
    {
        public List<(InstalledSoftware App, UninstallCommandSpec? Spec)> Calls { get; } = [];
        public UninstallResult Launch(InstalledSoftware app, UninstallCommandSpec? desktopSpec, CancellationToken cancel = default)
        {
            Calls.Add((app, desktopSpec));
            return new(app.Id, app.Name, app.Kind == AppInstallKind.Store ? UninstallStatus.Completed : UninstallStatus.Launched);
        }
    }

    private sealed class FakeLeftoverBackend : ILeftoverReader, IUserLeftoverWriter
    {
        public List<LeftoverItem> Items { get; } = [];
        public Dictionary<string, RegistryKeySnapshot> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<(string SubKey, string ValueName), RegistryValueSnapshot> RunValues { get; } = [];
        public TargetCheckOutcome NextVerifyOutcome { get; set; } = TargetCheckOutcome.ConfirmedMissing;
        public int DeleteCalls { get; private set; }

        public IReadOnlyList<LeftoverItem> ListAll() => Items;
        public TargetCheckOutcome VerifyTargetStillMissing(LeftoverItem item) => NextVerifyOutcome;
        public bool TrySnapshotKey(string subKey, out RegistryKeySnapshot? snapshot) => Keys.TryGetValue(subKey, out snapshot);
        public bool TrySnapshotRunValue(string subKey, string valueName, out RegistryValueSnapshot? snapshot) =>
            RunValues.TryGetValue((subKey, valueName), out snapshot);
        public bool KeyExists(string subKey) => Keys.ContainsKey(subKey);
        public bool RunValueExists(string subKey, string valueName) => RunValues.ContainsKey((subKey, valueName));
        public void DeleteKeyTree(string subKey) { DeleteCalls++; Keys.Remove(subKey); }
        public void DeleteRunValue(string subKey, string valueName) { DeleteCalls++; RunValues.Remove((subKey, valueName)); }
        public void RestoreKey(string subKey, RegistryKeySnapshot snapshot) => Keys[subKey] = snapshot;
        public void RestoreRunValue(string subKey, RegistryValueSnapshot snapshot) => RunValues[(subKey, snapshot.Name)] = snapshot;
    }

    [Theory]
    [InlineData(@"""C:\Program Files\Vendor\App.exe"" --silent")]
    [InlineData(@"C:\Program Files\Vendor\App")]
    [InlineData(@"%ProgramFiles%\Vendor\App.exe")]
    [InlineData(@"%UNSET_VAR%\Vendor\App.exe")]
    [InlineData(@"\\nas-server\share\App.exe")]
    [InlineData(@"C:\Windows\System32\rundll32.exe shell32.dll,Control_RunDLL")]
    [InlineData(@"C:\Windows\System32\cmd.exe /c echo hi")]
    [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -File x.ps1")]
    [InlineData(@"C:\Windows\System32\svchost.exe -k netsvcs")]
    [InlineData(@"C:\Program Files\Windows Defender\MsMpEng.exe")]
    [InlineData(@"C:\Program Files\Intel\Driver\Tool.exe")]
    [InlineData(@"C:\Program Files\NVIDIA Corporation\Display\nvcontainer.exe")]
    [InlineData(@"C:\Program Files\Parallels\Tools\prl_cc.exe")]
    [InlineData(@"C:\Program Files\openPCManager\openPCManager.exe")]
    [InlineData(@"relative\bin\tool.exe")]
    public void FalsePositiveCorpus_NormalOrProtectedCommands_AreNeverFlaggedAsLeftovers(string rawCommand)
    {
        string? Expand(string s) => s
            .Replace("%ProgramFiles%", @"C:\Program Files", StringComparison.OrdinalIgnoreCase);

        if (!LeftoverPolicy.TryExtractExecutableTarget(rawCommand, Expand, out var target) || target is null)
        {
            return; // Safely ignored as non-eligible/protected/ambiguous.
        }

        // For eligible paths (%ProgramFiles%\Vendor\App.exe, C:\Program Files\Vendor\App.exe, omitted .exe):
        // simulate existing file, running process, removable drive, unreadable dir, and reparse ancestor.
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { target };
        Assert.NotEqual(TargetCheckOutcome.ConfirmedMissing,
            LeftoverPolicy.EvaluateMissingTarget(target, _ => true, _ => false, _ => TargetCheckOutcome.Exists));
        Assert.NotEqual(TargetCheckOutcome.ConfirmedMissing,
            LeftoverPolicy.EvaluateMissingTarget(target, _ => true, _ => false, _ => TargetCheckOutcome.ConfirmedMissing, running));
        Assert.NotEqual(TargetCheckOutcome.ConfirmedMissing,
            LeftoverPolicy.EvaluateMissingTarget(target, _ => false, _ => false, _ => TargetCheckOutcome.ConfirmedMissing));
        Assert.NotEqual(TargetCheckOutcome.ConfirmedMissing,
            LeftoverPolicy.EvaluateMissingTarget(target, _ => true, _ => true, _ => TargetCheckOutcome.ConfirmedMissing));
        Assert.NotEqual(TargetCheckOutcome.ConfirmedMissing,
            LeftoverPolicy.EvaluateMissingTarget(target, _ => true, _ => false, _ => TargetCheckOutcome.Indeterminate));
    }

    [Fact]
    public void UninstallPolicy_And_Engine_Validate_Commands_BlockElevated_And_EnforceSingleUse()
    {
        var ct = TestContext.Current.CancellationToken;
        var sysDir = @"C:\Windows\System32";
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Apps\Contoso\unins000.exe",
            @"C:\Program Files\Widget\uninstall.exe",
        };
        bool Exists(string p) => existing.Contains(p);
        string? Expand(string s) => s.Replace("%SystemDrive%", "C:", StringComparison.OrdinalIgnoreCase);

        // MSI /I normalized to /X with System32\msiexec.exe
        Assert.True(UninstallPolicy.TryParseDesktopUninstallCommand(
            "MsiExec.exe /I{12345678-1234-1234-1234-1234567890ab}", Exists, Expand, sysDir, out var msiSpec));
        Assert.Equal(@"C:\Windows\System32\msiexec.exe", msiSpec!.FilePath);
        Assert.Equal("/X{12345678-1234-1234-1234-1234567890AB}", msiSpec.Arguments);
        Assert.True(msiSpec.IsMsi);

        // Quoted and unquoted exe paths
        Assert.True(UninstallPolicy.TryParseDesktopUninstallCommand(@"""C:\Apps\Contoso\unins000.exe"" /VERYSILENT", Exists, Expand, sysDir, out var qSpec));
        Assert.Equal(@"C:\Apps\Contoso\unins000.exe", qSpec!.FilePath);
        Assert.True(UninstallPolicy.TryParseDesktopUninstallCommand(@"C:\Program Files\Widget\uninstall.exe", Exists, Expand, sysDir, out var uSpec));
        Assert.Equal(@"C:\Program Files\Widget\uninstall.exe", uSpec!.FilePath);

        // Dangerous / invalid commands rejected
        Assert.False(UninstallPolicy.TryParseDesktopUninstallCommand(@"C:\Windows\System32\cmd.exe /c del *", Exists, Expand, sysDir, out _));
        Assert.False(UninstallPolicy.TryParseDesktopUninstallCommand(@"C:\Windows\System32\powershell.exe -Command hi", Exists, Expand, sysDir, out _));
        Assert.False(UninstallPolicy.TryParseDesktopUninstallCommand(@"""C:\Apps\Contoso\unins000.exe"" & calc.exe", Exists, Expand, sysDir, out _));
        Assert.False(UninstallPolicy.TryParseDesktopUninstallCommand(@"""C:\Apps\Missing\unins000.exe""", Exists, Expand, sysDir, out _));

        // Store validation & protected package block
        Assert.True(UninstallPolicy.IsValidStorePackageFullName("Contoso.Reader_1.2.3.0_x64__abc123def456"));
        Assert.False(UninstallPolicy.IsValidStorePackageFullName("Bad';Remove-Item C:\\"));
        Assert.True(UninstallPolicy.IsProtectedStorePackage("Microsoft.SecHealthUI_1000.29700.1004.0_arm64__8wekyb3d8bbwe"));
        Assert.True(UninstallPolicy.IsProtectedStorePackage("Microsoft.WindowsStore_22401.1400.0.0_x64__8wekyb3d8bbwe"));
        Assert.False(UninstallPolicy.IsProtectedStorePackage("Contoso.Reader_1.2.3.0_x64__abc123def456"));

        // Engine checks: elevated blocked, single-use enforced, valid desktop launched
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var gate = new ApprovalGate(clock);
        var desktopApp = new InstalledSoftware(
            UninstallPolicy.MakeId(AppRegistryScope.CurrentUser, "Contoso"),
            "Contoso", "Contoso Inc.", "1.0", AppInstallKind.Desktop, AppRegistryScope.CurrentUser,
            50_000_000, null, @"C:\Apps\Contoso", @"""C:\Apps\Contoso\unins000.exe""", null, IsProtected: false);
        var reader = new FakeAppReader([desktopApp]);
        var launcher = new FakeUninstallLauncher();

        var elevatedEngine = new UninstallEngine(reader, launcher, () => true, Exists, Expand, sysDir, clock);
        Assert.True(gate.ProposeUninstall(desktopApp));
        var elevRes = elevatedEngine.Execute(gate.ApproveUninstall(desktopApp)!, ct);
        Assert.Equal(UninstallStatus.BlockedElevated, elevRes.Status);
        Assert.Empty(launcher.Calls);

        var normalEngine = new UninstallEngine(reader, launcher, () => false, Exists, Expand, sysDir, clock);
        Assert.True(gate.ProposeUninstall(desktopApp));
        var approval = gate.ApproveUninstall(desktopApp)!;
        var okRes = normalEngine.Execute(approval, ct);
        Assert.Equal(UninstallStatus.Launched, okRes.Status);
        Assert.Single(launcher.Calls);
        Assert.Throws<InvalidOperationException>(() => normalEngine.Execute(approval, ct));
    }

    [Fact]
    public void LeftoverEngine_DefaultSelection_BackupBeforeDelete_TargetReverify_And_RestoreRoundTrip()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "opcm-leftover-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var clock = new ManualClock(DateTimeOffset.UtcNow);
            var gate = new ApprovalGate(clock);
            var backend = new FakeLeftoverBackend();

            var cmSubKey = @"Software\Classes\*\shell\OldContoso";
            var cmItem = new LeftoverItem(
                LeftoverPolicy.MakeId(LeftoverKind.ContextMenuCurrentUser, @"HKCU\" + cmSubKey, @"C:\Apps\OldContoso\app.exe"),
                "Open with OldContoso", LeftoverKind.ContextMenuCurrentUser, LeftoverScope.CurrentUser,
                RequiresElevation: false, @"HKCU\" + cmSubKey, @"C:\Apps\OldContoso\app.exe", "target_missing", "HKCU", cmSubKey);

            var runSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
            var runItem = new LeftoverItem(
                LeftoverPolicy.MakeId(LeftoverKind.StartupRunCurrentUser, $@"HKCU\{runSubKey}\OldAgent", @"C:\Apps\OldAgent\agent.exe"),
                "OldAgent", LeftoverKind.StartupRunCurrentUser, LeftoverScope.CurrentUser,
                RequiresElevation: false, $@"HKCU\{runSubKey}\OldAgent", @"C:\Apps\OldAgent\agent.exe", "target_missing", "HKCU", runSubKey, ValueName: "OldAgent");

            var svcItem = new LeftoverItem(
                LeftoverPolicy.MakeId(LeftoverKind.BrokenService, @"HKLM\SYSTEM\CurrentControlSet\Services\OldSvc", @"C:\Apps\OldSvc\svc.exe"),
                "OldSvc", LeftoverKind.BrokenService, LeftoverScope.Machine,
                RequiresElevation: true, @"HKLM\SYSTEM\CurrentControlSet\Services\OldSvc", @"C:\Apps\OldSvc\svc.exe", "service_missing", "HKLM", @"SYSTEM\CurrentControlSet\Services\OldSvc", ServiceName: "OldSvc");

            Assert.True(LeftoverPolicy.IsDefaultSelected(cmItem));
            Assert.True(LeftoverPolicy.IsDefaultSelected(runItem));
            Assert.False(LeftoverPolicy.IsDefaultSelected(svcItem));

            var cmSnap = new RegistryKeySnapshot("",
                [new RegistryValueSnapshot("", "String", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes("Open with OldContoso")))],
                [new RegistryKeySnapshot("command", [new RegistryValueSnapshot("", "String", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(@"""C:\Apps\OldContoso\app.exe"" ""%1""")))], [])]);
            var runSnap = new RegistryValueSnapshot("OldAgent", "String", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(@"""C:\Apps\OldAgent\agent.exe""")));

            backend.Items.AddRange([cmItem, runItem, svcItem]);
            backend.Keys[cmSubKey] = cmSnap;
            backend.RunValues[(runSubKey, "OldAgent")] = runSnap;

            // 1. Backup failure MUST abort BEFORE deleting registry
            var blockingFile = Path.Combine(tempDir, "not-a-dir");
            File.WriteAllText(blockingFile, "block");
            var brokenEngine = new LeftoverEngine(backend, backend, new LeftoverBackupStore(blockingFile, clock), clock);
            Assert.True(gate.ProposeLeftoverChange([cmItem.Id], isRestore: false));
            var failRes = brokenEngine.RemoveApproved(gate.ApproveLeftoverChange([cmItem.Id], isRestore: false)!, ct);
            Assert.Equal(LeftoverActionStatus.BackupFailed, failRes.Results[0].Status);
            Assert.Equal(0, backend.DeleteCalls);
            Assert.True(backend.KeyExists(cmSubKey));

            // 2. Target re-appearing aborts removal
            var store = new LeftoverBackupStore(Path.Combine(tempDir, "backups"), clock);
            var engine = new LeftoverEngine(backend, backend, store, clock);
            backend.NextVerifyOutcome = TargetCheckOutcome.Exists;
            Assert.True(gate.ProposeLeftoverChange([cmItem.Id], isRestore: false));
            var existsRes = engine.RemoveApproved(gate.ApproveLeftoverChange([cmItem.Id], isRestore: false)!, ct);
            Assert.Equal(LeftoverActionStatus.TargetExistsNow, existsRes.Results[0].Status);
            Assert.Equal(0, backend.DeleteCalls);

            // 3. Remove current-user items + refuse service without elevation
            backend.NextVerifyOutcome = TargetCheckOutcome.ConfirmedMissing;
            string[] batch = [cmItem.Id, runItem.Id, svcItem.Id];
            Assert.True(gate.ProposeLeftoverChange(batch, isRestore: false));
            var remRes = engine.RemoveApproved(gate.ApproveLeftoverChange(batch, isRestore: false)!, ct);
            Assert.Equal(2, remRes.SucceededCount);
            Assert.Equal(1, remRes.SkippedCount);
            Assert.False(backend.KeyExists(cmSubKey));
            Assert.False(backend.RunValueExists(runSubKey, "OldAgent"));
            Assert.Equal(2, store.LoadAll(out var unread).Count);
            Assert.False(unread);

            // 4. Full exact restore round-trip
            string[] restoreIds = [cmItem.Id, runItem.Id];
            Assert.True(gate.ProposeLeftoverChange(restoreIds, isRestore: true));
            var restoreRes = engine.RestoreApproved(gate.ApproveLeftoverChange(restoreIds, isRestore: true)!, ct);
            Assert.Equal(2, restoreRes.SucceededCount);
            Assert.True(backend.KeyExists(cmSubKey));
            Assert.True(backend.RunValueExists(runSubKey, "OldAgent"));
            Assert.Empty(store.LoadAll(out _));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ViewModels_Wire_Real_Uninstall_And_Leftovers()
    {
        Loc.Apply("zh-Hans");
        var overlay = new OverlayViewModel();
        var app = new InstalledSoftware(
            UninstallPolicy.MakeId(AppRegistryScope.CurrentUser, "ContosoApp"),
            "ContosoApp", "Contoso", "2.0", AppInstallKind.Desktop, AppRegistryScope.CurrentUser,
            100_000_000, null, @"C:\Apps\Contoso", @"""C:\Apps\Contoso\unins000.exe""", null, false);
        var uvm = new UninstallViewModel(overlay, isElevated: false, new FakeAppReader([app]),
            (approved, _) => new(approved.AppId, approved.AppName, UninstallStatus.Launched));
        Assert.True(uvm.IsReal);
        Assert.Single(uvm.Shown);
        uvm.UninstallCommand.Execute(uvm.Shown[0]);
        Assert.True(overlay.IsOpen);
        overlay.CloseCommand.Execute(null);

        var loUser = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.ContextMenuCurrentUser, @"HKCU\Software\Classes\*\shell\Old", @"C:\Old\a.exe"),
            "Old Menu", LeftoverKind.ContextMenuCurrentUser, LeftoverScope.CurrentUser,
            false, @"HKCU\Software\Classes\*\shell\Old", @"C:\Old\a.exe", "target_missing", "HKCU", @"Software\Classes\*\shell\Old");
        var loMachine = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.BrokenService, @"HKLM\SYSTEM\CurrentControlSet\Services\OldSvc", @"C:\Old\s.exe"),
            "OldSvc", LeftoverKind.BrokenService, LeftoverScope.Machine,
            true, @"HKLM\SYSTEM\CurrentControlSet\Services\OldSvc", @"C:\Old\s.exe", "service_missing", "HKLM", @"SYSTEM\CurrentControlSet\Services\OldSvc", ServiceName: "OldSvc");

        var lvm = new LeftoversViewModel(
            overlay,
            new FakeLeftoverBackend { Items = { loUser, loMachine } },
            (_, _) => new(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, 0, 0, []),
            (_, _) => new(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, 0, 0, []),
            () => []);
        Assert.True(lvm.IsReal);
        Assert.Single(lvm.Rows);
        Assert.True(lvm.Rows[0].IsChecked); // Current-user leftover default-selected
        Assert.Single(lvm.ReadOnlyRows);
        Assert.False(lvm.ReadOnlyRows[0].IsChecked); // Machine/service NOT default-selected
    }

    private sealed class FakeMachineLeftoverHelperBackend : IHelperBackend
    {
        public List<LeftoverItem> Items { get; } = [];
        public Dictionary<string, RegistryKeySnapshot> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<(string SubKey, string ValueName), RegistryValueSnapshot> RunValues { get; } = [];
        public Dictionary<string, bool> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, (int Type, int Start, int? Delayed)> Services { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, LeftoverBackupRecord> Backups { get; } = new(StringComparer.Ordinal);
        public TargetCheckOutcome NextVerifyOutcome { get; set; } = TargetCheckOutcome.ConfirmedMissing;
        public bool FailBackupSave { get; set; }
        public bool FailNextVerifyRead { get; set; }
        public int WriteCalls { get; private set; }

        public bool TryFindMachineStartup(StartupSourceKind source, string? valueName, string? taskPath, out StartupEntry? entry) { entry = null; return false; }
        public bool TryReadMachineApprovedBytes(StartupSourceKind source, string valueName, out byte[]? bytes) { bytes = null; return false; }
        public void WriteMachineApprovedBytes(StartupSourceKind source, string valueName, byte[]? bytes) { }
        public DefenderPuaState ReadDefenderPuaState() => new(false, false, false, null);
        public bool TrySetDefenderPua(ProtectionMode target, out int errorCode) { errorCode = 0; return false; }
        public bool SaveOriginalPuaBackupIfAbsent(ProtectionMode originalMode, DateTimeOffset recordedAt) => false;
        public DefenderPuaBackupRecord? LoadTrustedPuaBackup() => null;
        public void DeleteTrustedPuaBackup() { }
        public bool SaveTrustedStartupBackupIfAbsent(StartupBackupRecord record) => false;
        public StartupBackupRecord? LoadTrustedStartupBackup(string entryId) => null;
        public void DeleteTrustedStartupBackup(string entryId) { }

        public bool TryReadMachineTaskEnabled(string taskPath, out bool enabled)
        {
            if (FailNextVerifyRead)
            {
                enabled = true;
                return true;
            }

            return Tasks.TryGetValue(taskPath, out enabled);
        }

        public void WriteMachineTaskEnabled(string taskPath, bool enabled)
        {
            WriteCalls++;
            Tasks[taskPath] = enabled;
        }

        public bool TryFindMachineLeftover(LeftoverKind kind, string? registrySubKey, string? valueName, string? taskPath, string? serviceName, out LeftoverItem? item)
        {
            item = Items.FirstOrDefault(i =>
                i.Kind == kind
                && (kind == LeftoverKind.ContextMenuMachine
                    ? string.Equals(i.RegistrySubKey, registrySubKey, StringComparison.OrdinalIgnoreCase)
                    : kind == LeftoverKind.StartupRunMachine
                        ? string.Equals(i.RegistrySubKey, registrySubKey, StringComparison.OrdinalIgnoreCase)
                          && string.Equals(i.ValueName, valueName, StringComparison.OrdinalIgnoreCase)
                        : kind == LeftoverKind.ScheduledTaskMachine
                            ? string.Equals(i.TaskPath, taskPath, StringComparison.OrdinalIgnoreCase)
                            : string.Equals(i.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase)));
            return item is not null;
        }

        public TargetCheckOutcome VerifyMachineLeftoverTargetMissing(LeftoverItem item) => NextVerifyOutcome;
        public bool TrySnapshotMachineKey(string subKey, out RegistryKeySnapshot? snapshot) => Keys.TryGetValue(subKey, out snapshot);
        public bool TrySnapshotMachineRunValue(string subKey, string valueName, out RegistryValueSnapshot? snapshot) =>
            RunValues.TryGetValue((subKey, valueName), out snapshot);
        public bool MachineKeyExists(string subKey) => FailNextVerifyRead || Keys.ContainsKey(subKey);
        public bool MachineRunValueExists(string subKey, string valueName) => FailNextVerifyRead || RunValues.ContainsKey((subKey, valueName));
        public void DeleteMachineKeyTree(string subKey) { WriteCalls++; Keys.Remove(subKey); }
        public void DeleteMachineRunValue(string subKey, string valueName) { WriteCalls++; RunValues.Remove((subKey, valueName)); }
        public void RestoreMachineKey(string subKey, RegistryKeySnapshot snapshot) { WriteCalls++; Keys[subKey] = snapshot; }
        public void RestoreMachineRunValue(string subKey, RegistryValueSnapshot snapshot) { WriteCalls++; RunValues[(subKey, snapshot.Name)] = snapshot; }

        public bool TryReadServiceConfig(string serviceName, out int serviceType, out int startValue, out int? delayedAutoStart)
        {
            if (Services.TryGetValue(serviceName, out var cfg))
            {
                serviceType = cfg.Type;
                startValue = FailNextVerifyRead ? 3 : cfg.Start;
                delayedAutoStart = cfg.Delayed;
                return true;
            }

            serviceType = 0;
            startValue = 0;
            delayedAutoStart = null;
            return false;
        }

        public void WriteServiceStartConfig(string serviceName, int startValue, int? delayedAutoStart, bool updateDelayedAutoStart = false)
        {
            WriteCalls++;
            var cur = Services[serviceName];
            Services[serviceName] = (cur.Type, startValue, updateDelayedAutoStart ? delayedAutoStart : cur.Delayed);
        }

        public bool SaveTrustedLeftoverBackupIfAbsent(LeftoverBackupRecord record)
        {
            if (FailBackupSave)
            {
                throw new IOException("Simulated backup failure.");
            }

            return Backups.TryAdd(record.Id, record);
        }

        public LeftoverBackupRecord? LoadTrustedLeftoverBackup(string leftoverId) =>
            Backups.TryGetValue(leftoverId, out var r) ? r : null;

        public void DeleteTrustedLeftoverBackup(string leftoverId) => Backups.Remove(leftoverId);
    }

    private sealed class FakeHelperTransport(bool available, Func<HelperRequest, HelperResponse> handler) : IHelperTransport
    {
        public bool IsAvailable { get; } = available;
        public List<HelperRequest> Sent { get; } = [];
        public HelperResponse Send(HelperRequest request, CancellationToken cancel = default)
        {
            Sent.Add(request);
            return handler(request);
        }
    }

    [Fact]
    public void HelperDispatcher_Validates_And_Rejects_Unsafe_Leftover_And_Service_Requests()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
        var backend = new FakeMachineLeftoverHelperBackend();
        var dispatcher = new HelperDispatcher(backend, clock);

        var validId = LeftoverPolicy.MakeId(LeftoverKind.ContextMenuMachine, @"HKLM\Software\Classes\*\shell\OldApp", @"C:\Apps\Old.exe");

        // Reject bad IDs, traversal, RunOnce, task under \Microsoft\Windows\, current-user kind, invalid service names
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.RemoveMachineLeftover, LeftoverKind: LeftoverKind.ContextMenuMachine, LeftoverId: "bad", RegistrySubKey: @"Software\Classes\*\shell\OldApp")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.RemoveMachineLeftover, LeftoverKind: LeftoverKind.ContextMenuMachine, LeftoverId: validId, RegistrySubKey: @"Software\Classes\*\shell\..\Evil")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.RemoveMachineLeftover, LeftoverKind: LeftoverKind.ContextMenuCurrentUser, LeftoverId: validId, RegistrySubKey: @"Software\Classes\*\shell\OldApp")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.RemoveMachineLeftover, LeftoverKind: LeftoverKind.StartupRunMachine, LeftoverId: validId, RegistrySubKey: @"Software\Microsoft\Windows\CurrentVersion\RunOnce", ValueName: "Old")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.RemoveMachineLeftover, LeftoverKind: LeftoverKind.ScheduledTaskMachine, LeftoverId: validId, TaskPath: @"\Microsoft\Windows\Task")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.DisableBrokenService, LeftoverKind: LeftoverKind.BrokenService, LeftoverId: validId, ServiceName: @"..\WinDefend")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.DisableBrokenService, LeftoverKind: LeftoverKind.BrokenService, LeftoverId: validId, ServiceName: " BadSpace")).Status);

        // Restore ops accept ONLY LeftoverId
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.RestoreMachineLeftover, LeftoverId: validId, RegistrySubKey: @"Software\Classes\*\shell\OldApp")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.RestoreServiceStart, LeftoverId: validId, ServiceName: "OldSvc")).Status);

        // Missing admin-trusted backup rejects restore
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(HelperRequest.RestoreMachineLeftover(validId)).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(HelperRequest.RestoreServiceStart(validId)).Status);

        // Kernel driver (Type=1) and protected service refused
        var drvItem = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.BrokenService, @"HKLM\SYSTEM\CurrentControlSet\Services\OldDrv", @"C:\Apps\OldDrv.sys"),
            "OldDrv", LeftoverKind.BrokenService, LeftoverScope.Machine, true,
            @"HKLM\SYSTEM\CurrentControlSet\Services\OldDrv", @"C:\Apps\OldDrv.sys", "service_missing",
            "HKLM", @"SYSTEM\CurrentControlSet\Services\OldDrv", ServiceName: "OldDrv");
        backend.Items.Add(drvItem);
        backend.Services["OldDrv"] = (Type: 1, Start: 3, Delayed: null);
        Assert.Equal(HelperStatus.Protected, dispatcher.Dispatch(HelperRequest.DisableBrokenService(drvItem)).Status);

        var protSvc = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.BrokenService, @"HKLM\SYSTEM\CurrentControlSet\Services\WinDefend", @"C:\Apps\x.exe"),
            "WinDefend", LeftoverKind.BrokenService, LeftoverScope.Machine, true,
            @"HKLM\SYSTEM\CurrentControlSet\Services\WinDefend", @"C:\Apps\x.exe", "service_missing",
            "HKLM", @"SYSTEM\CurrentControlSet\Services\WinDefend", ServiceName: "WinDefend");
        backend.Items.Add(protSvc);
        backend.Services["WinDefend"] = (Type: 0x10, Start: 2, Delayed: null);
        Assert.Equal(HelperStatus.Protected, dispatcher.Dispatch(HelperRequest.DisableBrokenService(protSvc)).Status);

        Assert.Equal(0, backend.WriteCalls);
    }

    [Fact]
    public void HelperDispatcher_MachineLeftovers_And_ServiceDisableOnly_RoundTrip()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
        var backend = new FakeMachineLeftoverHelperBackend();
        var dispatcher = new HelperDispatcher(backend, clock);

        // 1. HKLM Context Menu
        var cmSub = @"Software\Classes\*\shell\OldContoso";
        var cmItem = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.ContextMenuMachine, @"HKLM\" + cmSub, @"C:\Apps\OldContoso\app.exe"),
            "OldContoso", LeftoverKind.ContextMenuMachine, LeftoverScope.Machine, true,
            @"HKLM\" + cmSub, @"C:\Apps\OldContoso\app.exe", "target_missing", "HKLM", cmSub);
        backend.Items.Add(cmItem);
        backend.Keys[cmSub] = new RegistryKeySnapshot("", [], [new RegistryKeySnapshot("command", [new RegistryValueSnapshot("", "String", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(@"C:\Apps\OldContoso\app.exe")))], [])]);

        // 2. HKLM Run & WOW6432Node Run
        var run64Sub = @"Software\Microsoft\Windows\CurrentVersion\Run";
        var run32Sub = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        var run64 = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.StartupRunMachine, $@"HKLM\{run64Sub}\Old64", @"C:\Apps\Old64.exe"),
            "Old64", LeftoverKind.StartupRunMachine, LeftoverScope.Machine, true,
            $@"HKLM\{run64Sub}\Old64", @"C:\Apps\Old64.exe", "target_missing", "HKLM", run64Sub, ValueName: "Old64");
        var run32 = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.StartupRunMachine, $@"HKLM\{run32Sub}\Old32", @"C:\Apps\Old32.exe"),
            "Old32", LeftoverKind.StartupRunMachine, LeftoverScope.Machine, true,
            $@"HKLM\{run32Sub}\Old32", @"C:\Apps\Old32.exe", "target_missing", "HKLM", run32Sub, ValueName: "Old32");
        backend.Items.AddRange([run64, run32]);
        backend.RunValues[(run64Sub, "Old64")] = new RegistryValueSnapshot("Old64", "String", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(@"C:\Apps\Old64.exe")));
        backend.RunValues[(run32Sub, "Old32")] = new RegistryValueSnapshot("Old32", "String", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(@"C:\Apps\Old32.exe")));

        // 3. Machine Scheduled Task
        var taskItem = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.ScheduledTaskMachine, @"\Vendor\OldTask", @"C:\Apps\OldTask.exe"),
            "OldTask", LeftoverKind.ScheduledTaskMachine, LeftoverScope.Machine, true,
            @"\Vendor\OldTask", @"C:\Apps\OldTask.exe", "target_missing", "TaskScheduler", @"\Vendor\OldTask", TaskPath: @"\Vendor\OldTask");
        backend.Items.Add(taskItem);
        backend.Tasks[@"\Vendor\OldTask"] = true;

        // 4. Broken Win32 Service with DelayedAutostart=1 (disable-only!)
        var svcItem = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.BrokenService, @"HKLM\SYSTEM\CurrentControlSet\Services\OldSvc", @"C:\Apps\OldSvc.exe"),
            "OldSvc", LeftoverKind.BrokenService, LeftoverScope.Machine, true,
            @"HKLM\SYSTEM\CurrentControlSet\Services\OldSvc", @"C:\Apps\OldSvc.exe", "service_missing",
            "HKLM", @"SYSTEM\CurrentControlSet\Services\OldSvc", ServiceName: "OldSvc");
        backend.Items.Add(svcItem);
        backend.Services["OldSvc"] = (Type: 0x10, Start: 2, Delayed: 1);

        // Target reappears -> abort with zero writes
        backend.NextVerifyOutcome = TargetCheckOutcome.Exists;
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(HelperRequest.RemoveMachineLeftover(cmItem)).Status);
        Assert.Equal(0, backend.WriteCalls);
        backend.NextVerifyOutcome = TargetCheckOutcome.ConfirmedMissing;

        // Backup failure -> abort with zero writes
        backend.FailBackupSave = true;
        Assert.Equal(HelperStatus.Failed, dispatcher.Dispatch(HelperRequest.RemoveMachineLeftover(cmItem)).Status);
        Assert.Equal(0, backend.WriteCalls);
        backend.FailBackupSave = false;

        // Execute all 4 removals/disables
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RemoveMachineLeftover(cmItem)).Status);
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RemoveMachineLeftover(run64)).Status);
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RemoveMachineLeftover(run32)).Status);
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RemoveMachineLeftover(taskItem)).Status);
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.DisableBrokenService(svcItem)).Status);

        Assert.False(backend.Keys.ContainsKey(cmSub));
        Assert.False(backend.RunValues.ContainsKey((run64Sub, "Old64")));
        Assert.False(backend.RunValues.ContainsKey((run32Sub, "Old32")));
        Assert.False(backend.Tasks[@"\Vendor\OldTask"]);
        // Service still exists and is disabled (Start == 4); DelayedAutostart preserved in backup
        Assert.True(backend.Services.ContainsKey("OldSvc"));
        Assert.Equal(4, backend.Services["OldSvc"].Start);
        Assert.Equal(2, backend.Backups[svcItem.Id].PriorServiceStart);
        Assert.Equal(1, backend.Backups[svcItem.Id].PriorServiceDelayedAutoStart);

        // Already disabled returns AlreadyInState
        Assert.Equal(HelperStatus.AlreadyInState, dispatcher.Dispatch(HelperRequest.DisableBrokenService(svcItem)).Status);

        // Exact restore of all 5 items
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RestoreMachineLeftover(cmItem.Id)).Status);
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RestoreMachineLeftover(run64.Id)).Status);
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RestoreMachineLeftover(run32.Id)).Status);
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RestoreMachineLeftover(taskItem.Id)).Status);
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RestoreServiceStart(svcItem.Id)).Status);

        Assert.True(backend.Keys.ContainsKey(cmSub));
        Assert.True(backend.RunValues.ContainsKey((run64Sub, "Old64")));
        Assert.True(backend.RunValues.ContainsKey((run32Sub, "Old32")));
        Assert.True(backend.Tasks[@"\Vendor\OldTask"]);
        Assert.Equal((0x10, 2, (int?)1), backend.Services["OldSvc"]);
        Assert.Empty(backend.Backups);

        // Verify failure rolls back freshly created backup
        backend.FailNextVerifyRead = true;
        Assert.Equal(HelperStatus.VerifyFailed, dispatcher.Dispatch(HelperRequest.DisableBrokenService(svcItem)).Status);
        Assert.False(backend.Backups.ContainsKey(svcItem.Id));
    }

    [Fact]
    public void HelperEngine_And_LeftoversViewModel_Wire_Installed_Vs_Portable_Machine_Actions()
    {
        Loc.Apply("zh-Hans");
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var gate = new ApprovalGate(clock);

        var loSvc = new LeftoverItem(
            LeftoverPolicy.MakeId(LeftoverKind.BrokenService, @"HKLM\SYSTEM\CurrentControlSet\Services\OldSvc", @"C:\Old\s.exe"),
            "OldSvc", LeftoverKind.BrokenService, LeftoverScope.Machine,
            true, @"HKLM\SYSTEM\CurrentControlSet\Services\OldSvc", @"C:\Old\s.exe", "service_missing", "HKLM", @"SYSTEM\CurrentControlSet\Services\OldSvc", ServiceName: "OldSvc");

        // HelperEngine portable refusal + single-use + installed forward
        var req = HelperRequest.DisableBrokenService(loSvc);
        var offTransport = new FakeHelperTransport(false, _ => new(HelperStatus.Succeeded));
        var offEngine = new HelperEngine(offTransport, null, null, clock);
        Assert.True(gate.ProposeHelperAction(req));
        var offApproval = gate.ApproveHelperAction(req)!;
        Assert.Equal(HelperStatus.NotInstalled, offEngine.ExecuteLeftoverHelper(offApproval, ct).Status);
        Assert.Empty(offTransport.Sent);
        Assert.Throws<InvalidOperationException>(() => offEngine.ExecuteLeftoverHelper(offApproval, ct));

        var onTransport = new FakeHelperTransport(true, _ => new(HelperStatus.Succeeded));
        var onEngine = new HelperEngine(onTransport, null, null, clock);
        Assert.True(gate.ProposeHelperAction(req));
        Assert.Equal(HelperStatus.Succeeded, onEngine.ExecuteLeftoverHelper(gate.ApproveHelperAction(req)!, ct).Status);
        Assert.Single(onTransport.Sent);

        // ViewModel: portable keeps machine/service in ReadOnlyRows and hides admin restore button
        var overlay = new OverlayViewModel();
        var adminBackup = new LeftoverBackupRecord(
            loSvc.Id, loSvc.Name, loSvc.Kind, loSvc.Scope, loSvc.Location, loSvc.MissingTarget,
            "HKLM", loSvc.RegistrySubKey, null, null, null, null, null, loSvc.ServiceName,
            2, 1, clock.Now, clock.Now + LeftoverPolicy.Retention);

        var portableVm = new LeftoversViewModel(
            overlay,
            new FakeLeftoverBackend { Items = { loSvc } },
            (_, _) => new(clock.Now, clock.Now, 0, 0, 0, []),
            (_, _) => new(clock.Now, clock.Now, 0, 0, 0, []),
            () => [],
            executeMachineLeftover: null,
            loadAdminBackups: () => [adminBackup]);
        Assert.Empty(portableVm.MachineRows);
        Assert.Single(portableVm.ReadOnlyRows);
        Assert.Single(portableVm.Backups);
        Assert.False(portableVm.Backups[0].CanRestore);

        // ViewModel: installed exposes MachineRows (never auto-ticked) and admin restore via Overlay
        var installedVm = new LeftoversViewModel(
            overlay,
            new FakeLeftoverBackend { Items = { loSvc } },
            (_, _) => new(clock.Now, clock.Now, 0, 0, 0, []),
            (_, _) => new(clock.Now, clock.Now, 0, 0, 0, []),
            () => [],
            executeMachineLeftover: (_, _) => new(HelperStatus.Succeeded),
            loadAdminBackups: () => [adminBackup]);
        Assert.Empty(installedVm.ReadOnlyRows);
        var row = Assert.Single(installedVm.MachineRows);
        Assert.False(row.IsChecked);
        Assert.True(installedVm.Backups[0].CanRestore);

        installedVm.HandleMachineCommand.Execute(row);
        Assert.True(overlay.IsOpen);
        overlay.CloseCommand.Execute(null);

        installedVm.RestoreBackupCommand.Execute(installedVm.Backups[0]);
        Assert.True(overlay.IsOpen);
        overlay.CloseCommand.Execute(null);
    }
}
