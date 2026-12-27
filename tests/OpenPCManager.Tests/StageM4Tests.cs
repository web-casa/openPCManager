using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Hardening;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class StageM4Tests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-m4-");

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
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class StubSecurityReader(SecurityFacts facts) : ISecurityReader
    {
        public SecurityFacts Read() => facts;
    }

    private sealed class StubSystemMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(12, 4L << 30, 8L << 30, 100L << 30, 200L << 30, 0, 0);
    }

    private sealed class StubDefenderScanner : IDefenderScanner
    {
        public bool IsAvailable { get; set; } = true;
        public DefenderScanResult NextResult { get; set; } = new(DefenderScanType.Quick, DefenderScanStatus.Clean, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        public TaskCompletionSource<DefenderScanResult>? Pending { get; set; }
        public DefenderScanType? LastType { get; private set; }
        public string? LastPath { get; private set; }

        public async Task<DefenderScanResult> RunAsync(DefenderScanType scanType, string? customPath = null, CancellationToken cancel = default)
        {
            LastType = scanType;
            LastPath = customPath;
            if (Pending is not null)
            {
                using var reg = cancel.Register(() => Pending.TrySetResult(
                    new(scanType, DefenderScanStatus.Cancelled, -1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, customPath)));
                return await Pending.Task;
            }

            return NextResult with { ScanType = scanType, TargetPath = customPath };
        }
    }

    private sealed class FakeUserHardeningWriter : IUserHardeningWriter
    {
        public Dictionary<string, int> Values { get; } = new(StringComparer.Ordinal);
        public bool FailVerify { get; set; }

        public bool TryReadUserDword(string id, out bool hadValue, out int? value)
        {
            if (Values.TryGetValue(id, out var existing))
            {
                hadValue = true;
                value = existing;
            }
            else
            {
                hadValue = false;
                value = null;
            }

            return true;
        }

        public void WriteUserDword(string id, int? value)
        {
            if (FailVerify)
            {
                return;
            }

            if (value is { } v) Values[id] = v;
            else Values.Remove(id);
        }
    }

    private sealed class FakeUserContextMenuWriter : IUserContextMenuWriter
    {
        public sealed record Row(string Verb, string Display, string Command, bool HasLegacy, string? Kind = null, string? Base64 = null);
        public Dictionary<string, Row> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool TryReadEntry(
            string subKey, out string verbName, out string displayName, out string command,
            out bool hasLegacyDisable, out string? kind, out string? base64)
        {
            if (Entries.TryGetValue(subKey, out var row))
            {
                verbName = row.Verb;
                displayName = row.Display;
                command = row.Command;
                hasLegacyDisable = row.HasLegacy;
                kind = row.Kind;
                base64 = row.Base64;
                return true;
            }

            verbName = displayName = command = "";
            hasLegacyDisable = false;
            kind = base64 = null;
            return false;
        }

        public void WriteLegacyDisable(string subKey, bool setEmpty, string? restoreKind = null, string? restoreBase64 = null)
        {
            var cur = Entries[subKey];
            if (setEmpty)
            {
                Entries[subKey] = cur with { HasLegacy = true, Kind = "String", Base64 = "" };
            }
            else if (!string.IsNullOrEmpty(restoreKind) && restoreBase64 is not null)
            {
                Entries[subKey] = cur with { HasLegacy = true, Kind = restoreKind, Base64 = restoreBase64 };
            }
            else
            {
                Entries[subKey] = cur with { HasLegacy = false, Kind = null, Base64 = null };
            }
        }
    }

    private sealed class FakeM4HelperBackend : IHelperBackend
    {
        public Dictionary<string, (bool Had, int? Val)> HardeningState { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, HardeningBackupRecord> HardeningBackups { get; } = new(StringComparer.Ordinal);
        public bool DefenderActive { get; set; } = true;
        public bool ThirdPartyAv { get; set; }
        public bool? TamperProtected { get; set; }
        public bool SimulateWriteNoOp { get; set; }

        public Dictionary<string, FakeUserContextMenuWriter.Row> MenuEntries { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ContextMenuBackupRecord> MenuBackups { get; } = new(StringComparer.Ordinal);

        public bool TryReadMachineHardeningState(string id, out bool hadValue, out int? value, out bool defenderActive, out bool thirdPartyAv, out bool? tamperProtected)
        {
            defenderActive = DefenderActive;
            thirdPartyAv = ThirdPartyAv;
            tamperProtected = TamperProtected;
            if (HardeningState.TryGetValue(id, out var st))
            {
                hadValue = st.Had;
                value = st.Val;
            }
            else
            {
                hadValue = false;
                value = null;
            }

            return true;
        }

        public bool TryWriteMachineHardening(string id, int? value, out int errorCode)
        {
            errorCode = 0;
            if (SimulateWriteNoOp)
            {
                return false;
            }

            HardeningState[id] = value is { } v ? (true, v) : (false, null);
            return true;
        }

        public bool SaveTrustedHardeningBackupIfAbsent(HardeningBackupRecord record) => HardeningBackups.TryAdd(record.Id, record);
        public HardeningBackupRecord? LoadTrustedHardeningBackup(string id) => HardeningBackups.GetValueOrDefault(id);
        public void DeleteTrustedHardeningBackup(string id) => HardeningBackups.Remove(id);

        public bool TryReadMachineContextMenu(string subKey, out string verbName, out string displayName, out string command, out bool hasLegacyDisable, out string? kind, out string? base64)
        {
            if (MenuEntries.TryGetValue(subKey, out var row))
            {
                verbName = row.Verb;
                displayName = row.Display;
                command = row.Command;
                hasLegacyDisable = row.HasLegacy;
                kind = row.Kind;
                base64 = row.Base64;
                return true;
            }

            verbName = displayName = command = "";
            hasLegacyDisable = false;
            kind = base64 = null;
            return false;
        }

        public void WriteMachineContextMenuLegacyDisable(string subKey, bool setEmpty, string? restoreKind = null, string? restoreBase64 = null)
        {
            var cur = MenuEntries[subKey];
            MenuEntries[subKey] = setEmpty
                ? cur with { HasLegacy = true, Kind = "String", Base64 = "" }
                : !string.IsNullOrEmpty(restoreKind) && restoreBase64 is not null
                    ? cur with { HasLegacy = true, Kind = restoreKind, Base64 = restoreBase64 }
                    : cur with { HasLegacy = false, Kind = null, Base64 = null };
        }

        public bool SaveTrustedContextMenuBackupIfAbsent(ContextMenuBackupRecord record) => MenuBackups.TryAdd(record.Id, record);
        public ContextMenuBackupRecord? LoadTrustedContextMenuBackup(string id) => MenuBackups.GetValueOrDefault(id);
        public void DeleteTrustedContextMenuBackup(string id) => MenuBackups.Remove(id);

        // Unused Stage 4/5 methods
        public bool TryFindMachineStartup(StartupSourceKind source, string? valueName, string? taskPath, out StartupEntry? entry) { entry = null; return false; }
        public bool TryReadMachineApprovedBytes(StartupSourceKind source, string valueName, out byte[]? bytes) { bytes = null; return false; }
        public void WriteMachineApprovedBytes(StartupSourceKind source, string valueName, byte[]? bytes) { }
        public bool TryReadMachineTaskEnabled(string taskPath, out bool enabled) { enabled = false; return false; }
        public void WriteMachineTaskEnabled(string taskPath, bool enabled) { }
        public DefenderPuaState ReadDefenderPuaState() => new(true, false, false, ProtectionMode.Off);
        public bool TrySetDefenderPua(ProtectionMode target, out int errorCode) { errorCode = 0; return true; }
        public bool SaveOriginalPuaBackupIfAbsent(ProtectionMode originalMode, DateTimeOffset recordedAt) => false;
        public DefenderPuaBackupRecord? LoadTrustedPuaBackup() => null;
        public void DeleteTrustedPuaBackup() { }
        public bool SaveTrustedStartupBackupIfAbsent(StartupBackupRecord record) => false;
        public StartupBackupRecord? LoadTrustedStartupBackup(string entryId) => null;
        public void DeleteTrustedStartupBackup(string entryId) { }
        public bool TryFindMachineLeftover(LeftoverKind kind, string? registrySubKey, string? valueName, string? taskPath, string? serviceName, out LeftoverItem? item) { item = null; return false; }
        public TargetCheckOutcome VerifyMachineLeftoverTargetMissing(LeftoverItem item) => TargetCheckOutcome.Indeterminate;
        public bool TrySnapshotMachineKey(string subKey, out RegistryKeySnapshot? snapshot) { snapshot = null; return false; }
        public bool TrySnapshotMachineRunValue(string subKey, string valueName, out RegistryValueSnapshot? snapshot) { snapshot = null; return false; }
        public bool MachineKeyExists(string subKey) => false;
        public bool MachineRunValueExists(string subKey, string valueName) => false;
        public void DeleteMachineKeyTree(string subKey) { }
        public void DeleteMachineRunValue(string subKey, string valueName) { }
        public void RestoreMachineKey(string subKey, RegistryKeySnapshot snapshot) { }
        public void RestoreMachineRunValue(string subKey, RegistryValueSnapshot snapshot) { }
        public bool TryReadServiceConfig(string serviceName, out int serviceType, out int startValue, out int? delayedAutoStart) { serviceType = 0; startValue = 0; delayedAutoStart = null; return false; }
        public void WriteServiceStartConfig(string serviceName, int startValue, int? delayedAutoStart, bool updateDelayedAutoStart = false) { }
        public bool SaveTrustedLeftoverBackupIfAbsent(LeftoverBackupRecord record) => false;
        public LeftoverBackupRecord? LoadTrustedLeftoverBackup(string leftoverId) => null;
        public void DeleteTrustedLeftoverBackup(string leftoverId) { }
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative\\path")]
    [InlineData(@"\\server\share\dir")]
    [InlineData("//server/share/dir")]
    [InlineData(@"C:\definitely-missing-opcm-dir-123456")]
    public async Task DefenderScanner_Rejects_Invalid_Custom_Paths(string path)
    {
        var scanner = new DefenderScanner();
        if (!scanner.IsAvailable)
        {
            return;
        }

        var result = await scanner.RunAsync(DefenderScanType.CustomPath, path, TestContext.Current.CancellationToken);
        Assert.Equal(DefenderScanStatus.InvalidPath, result.Status);
    }

    [Fact]
    public void HardeningEngine_BacksUp_Applies_Verifies_And_Restores_Exact_Prior_State()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var writer = new FakeUserHardeningWriter();
        writer.Values[HardeningCatalog.ExplorerExtensions] = 1; // existing DWORD
        // ExplorerAutoRun intentionally absent before apply

        var store = new HardeningBackupStore(Path.Combine(_root.FullName, "hardening-backups"));
        var engine = new HardeningEngine(writer, store, clock);
        var gate = new ApprovalGate(clock);

        // Machine item rejected by user proposal.
        Assert.False(gate.ProposeHardeningChange(new(HardeningCatalog.DefenderMaps, false)));

        // Apply explorer.extensions (1 -> 0) and restore (-> 1)
        var reqExt = new HardeningChangeRequest(HardeningCatalog.ExplorerExtensions, false);
        Assert.True(gate.ProposeHardeningChange(reqExt));
        var appExt = gate.ApproveHardeningChange(reqExt)!;
        Assert.Equal(HardeningActionStatus.Applied, engine.ExecuteUserChange(appExt).Status);
        Assert.Equal(0, writer.Values[HardeningCatalog.ExplorerExtensions]);
        Assert.Throws<InvalidOperationException>(() => engine.ExecuteUserChange(appExt));

        var restoreExt = new HardeningChangeRequest(HardeningCatalog.ExplorerExtensions, true);
        Assert.True(gate.ProposeHardeningChange(restoreExt));
        Assert.Equal(HardeningActionStatus.Restored, engine.ExecuteUserChange(gate.ApproveHardeningChange(restoreExt)!).Status);
        Assert.Equal(1, writer.Values[HardeningCatalog.ExplorerExtensions]);
        Assert.Null(store.Load(HardeningCatalog.ExplorerExtensions));

        // Apply explorer.autorun (absent -> 255) and restore (-> absent)
        var reqAuto = new HardeningChangeRequest(HardeningCatalog.ExplorerAutoRun, false);
        Assert.True(gate.ProposeHardeningChange(reqAuto));
        Assert.Equal(HardeningActionStatus.Applied, engine.ExecuteUserChange(gate.ApproveHardeningChange(reqAuto)!).Status);
        Assert.Equal(255, writer.Values[HardeningCatalog.ExplorerAutoRun]);

        var restoreAuto = new HardeningChangeRequest(HardeningCatalog.ExplorerAutoRun, true);
        Assert.True(gate.ProposeHardeningChange(restoreAuto));
        Assert.Equal(HardeningActionStatus.Restored, engine.ExecuteUserChange(gate.ApproveHardeningChange(restoreAuto)!).Status);
        Assert.False(writer.Values.ContainsKey(HardeningCatalog.ExplorerAutoRun));

        // Failed verify cleans newly created backup.
        writer.FailVerify = true;
        Assert.True(gate.ProposeHardeningChange(reqAuto));
        Assert.Equal(HardeningActionStatus.VerifyFailed, engine.ExecuteUserChange(gate.ApproveHardeningChange(reqAuto)!).Status);
        Assert.Null(store.Load(HardeningCatalog.ExplorerAutoRun));
    }

    [Fact]
    public void HelperDispatcher_Ops_9_To_12_Enforce_Isolation_Backup_And_TamperProtection()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var backend = new FakeM4HelperBackend();
        backend.HardeningState[HardeningCatalog.DefenderMaps] = (true, 0);
        backend.HardeningState[HardeningCatalog.RdpDisable] = (true, 0);
        var dispatcher = new HelperDispatcher(backend, clock);

        // Cross-operation contamination & invalid IDs rejected.
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(HelperRequest.ApplyHardening(HardeningCatalog.ExplorerExtensions)).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.ApplyHardening, HardeningId: HardeningCatalog.DefenderMaps, ValueName: "bad")).Status);

        // TamperProtection rolls back newly created backup.
        backend.TamperProtected = true;
        backend.SimulateWriteNoOp = true;
        Assert.Equal(HelperStatus.TamperProtected, dispatcher.Dispatch(HelperRequest.ApplyHardening(HardeningCatalog.DefenderMaps)).Status);
        Assert.Empty(backend.HardeningBackups);

        // Apply & restore Defender MAPS cleanly.
        backend.TamperProtected = false;
        backend.SimulateWriteNoOp = false;
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.ApplyHardening(HardeningCatalog.DefenderMaps)).Status);
        Assert.Equal(2, backend.HardeningState[HardeningCatalog.DefenderMaps].Val);
        Assert.Single(backend.HardeningBackups);

        // Third-party AV blocks Defender hardening change.
        backend.ThirdPartyAv = true;
        Assert.Equal(HelperStatus.ThirdPartyAntivirusActive, dispatcher.Dispatch(HelperRequest.RestoreHardening(HardeningCatalog.DefenderMaps)).Status);
        backend.ThirdPartyAv = false;

        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RestoreHardening(HardeningCatalog.DefenderMaps)).Status);
        Assert.Equal(0, backend.HardeningState[HardeningCatalog.DefenderMaps].Val);
        Assert.Empty(backend.HardeningBackups);

        // Machine context menu ops 11/12.
        const string badSubKey = @"Software\Classes\*\shell\..\..\bad";
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(
            HelperOperation.DisableMachineContextMenu, RegistrySubKey: badSubKey,
            ContextMenuId: ContextMenuPolicy.MakeId(ContextMenuScope.Machine, badSubKey))).Status);

        const string subKey = @"Software\Classes\*\shell\ThirdPartyTool";
        var id = ContextMenuPolicy.MakeId(ContextMenuScope.Machine, subKey);
        backend.MenuEntries[subKey] = new("ThirdPartyTool", "Open with Demo", @"C:\Apps\Demo\demo.exe %1", HasLegacy: false);
        var entry = new ContextMenuEntry(id, "Open with Demo", "ThirdPartyTool", ContextMenuLocation.File, ContextMenuScope.Machine, subKey, @"C:\Apps\Demo\demo.exe %1", false, false, false);

        // ID mismatch rejected.
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(
            HelperOperation.DisableMachineContextMenu, RegistrySubKey: subKey, ContextMenuId: "cm-0000000000000000")).Status);

        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.DisableMachineContextMenu(entry)).Status);
        Assert.True(backend.MenuEntries[subKey].HasLegacy);
        Assert.Single(backend.MenuBackups);

        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.EnableMachineContextMenu(entry)).Status);
        Assert.False(backend.MenuEntries[subKey].HasLegacy);
        Assert.Empty(backend.MenuBackups);

        // Protected verb refused.
        const string openKey = @"Software\Classes\*\shell\open";
        var openEntry = new ContextMenuEntry(ContextMenuPolicy.MakeId(ContextMenuScope.Machine, openKey), "Open", "open", ContextMenuLocation.File, ContextMenuScope.Machine, openKey, @"C:\Apps\Demo\demo.exe %1", false, true, false);
        backend.MenuEntries[openKey] = new("open", "Open", @"C:\Apps\Demo\demo.exe %1", HasLegacy: false);
        Assert.Equal(HelperStatus.Protected, dispatcher.Dispatch(HelperRequest.DisableMachineContextMenu(openEntry)).Status);
    }

    [Fact]
    public void ContextMenuPolicy_And_Engine_Protect_Core_Verbs_And_Restore_LegacyDisable()
    {
        Assert.True(ContextMenuPolicy.IsProtected("open", "Open", @"C:\Apps\x.exe"));
        Assert.True(ContextMenuPolicy.IsProtected("properties", "Properties", @"C:\Apps\x.exe"));
        Assert.True(ContextMenuPolicy.IsProtected("Windows.Defender", "Scan", @"C:\Apps\x.exe"));
        Assert.True(ContextMenuPolicy.IsProtected("MyVerb", "MyApp", @"C:\Windows\System32\cmd.exe"));
        Assert.False(ContextMenuPolicy.IsProtected("DemoEdit", "Edit with Demo", @"C:\Apps\Demo\demo.exe"));

        foreach (var (_, prefix) in ContextMenuPolicy.AllowedLocations)
        {
            Assert.True(ContextMenuPolicy.IsSafeSubKey(prefix + "DemoVerb"));
            Assert.False(ContextMenuPolicy.IsSafeSubKey(prefix + @"nested\sub"));
            Assert.False(ContextMenuPolicy.IsSafeSubKey(prefix + ".."));
        }

        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var writer = new FakeUserContextMenuWriter();
        const string subKey = @"Software\Classes\Directory\Background\shell\DemoTool";
        var id = ContextMenuPolicy.MakeId(ContextMenuScope.CurrentUser, subKey);
        writer.Entries[subKey] = new("DemoTool", "Open Demo", @"C:\Apps\Demo\demo.exe", HasLegacy: false);
        var store = new ContextMenuBackupStore(Path.Combine(_root.FullName, "cm-backups"));
        var engine = new ContextMenuEngine(writer, store, clock);
        var gate = new ApprovalGate(clock);

        var disableReq = new ContextMenuChangeRequest(id, ContextMenuScope.CurrentUser, subKey, Disable: true);
        Assert.True(gate.ProposeContextMenuChange(disableReq));
        var approvedDisable = gate.ApproveContextMenuChange(disableReq)!;
        Assert.Equal(ContextMenuActionStatus.Disabled, engine.ExecuteUserChange(approvedDisable).Status);
        Assert.True(writer.Entries[subKey].HasLegacy);
        Assert.True(store.HasBackup(id));

        var enableReq = new ContextMenuChangeRequest(id, ContextMenuScope.CurrentUser, subKey, Disable: false);
        Assert.True(gate.ProposeContextMenuChange(enableReq));
        Assert.Equal(ContextMenuActionStatus.Enabled, engine.ExecuteUserChange(gate.ApproveContextMenuChange(enableReq)!).Status);
        Assert.False(writer.Entries[subKey].HasLegacy);
        Assert.False(store.HasBackup(id));
    }

    [Fact]
    public void CleanScope_Marks_Hardening_And_ContextMenu_Backup_Stores_As_Internal()
    {
        var local = Path.Combine(_root.FullName, "local");
        var appData = Path.Combine(local, "openPCManager");
        var journal = Path.Combine(appData, "journal");
        var quarantine = Path.Combine(appData, "quarantine");
        var hardeningBk = Path.Combine(appData, "hardening-backups");
        var cmBk = Path.Combine(appData, "contextmenu-backups");
        foreach (var d in new[] { journal, quarantine, hardeningBk, cmBk })
        {
            Directory.CreateDirectory(d);
        }

        string? Known(string t) => t.ToUpperInvariant() switch
        {
            "%LOCALAPPDATA%" => local,
            "%USERPROFILE%" => Path.Combine(_root.FullName, "profile"),
            _ => null,
        };
        var lowRules = RuleCatalog.All.Where(r => r.Risk == Risk.Low).ToList();
        var scope = CleanScope.ForRealUser(Known, lowRules, journal, quarantine, Path.GetFullPath,
            hardeningBackupsDir: hardeningBk, contextMenuBackupsDir: cmBk);
        Assert.True(scope.IsInternalStorePath(Path.Combine(hardeningBk, "explorer.extensions.json")));
        Assert.True(scope.IsInternalStorePath(Path.Combine(cmBk, "cm-0123456789abcdef.json")));
    }

    private sealed class StubContextMenuReader(List<ContextMenuEntry> entries) : IContextMenuReader
    {
        public IReadOnlyList<ContextMenuEntry> ListAll(Func<string, bool> hasUserBackup, Func<string, bool> hasMachineBackup) => entries;
    }

    private sealed class StubHardeningReader(List<HardeningItem> items) : IHardeningReader
    {
        public IReadOnlyList<HardeningItem> ReadAll(
            bool isInstalledBuild, Func<string, bool> hasMachineBackup, Func<bool> hasPuaBackup, SecurityFacts? preloadedFacts = null) => items;
    }

    [Fact]
    public void HardeningEngine_KeepsBackupWhenWriteSucceededButVerifyFailed()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var backupDir = Path.Combine(_root.FullName, "hbk-verify");
        var backups = new HardeningBackupStore(backupDir);
        var writer = new WriteThenFailReadWriter();
        writer.Values[HardeningCatalog.ExplorerAutoRun] = 145;
        var engine = new HardeningEngine(writer, backups, clock);
        var gate = new ApprovalGate(clock);

        var req = new HardeningChangeRequest(HardeningCatalog.ExplorerAutoRun, Restore: false);
        Assert.True(gate.ProposeHardeningChange(req));
        var res = engine.ExecuteUserChange(gate.ApproveHardeningChange(req)!);
        Assert.Equal(HardeningActionStatus.VerifyFailed, res.Status);
        // Write actually happened before read-back failed, so the sole backup MUST remain.
        Assert.NotNull(backups.Load(HardeningCatalog.ExplorerAutoRun));
    }

    private sealed class WriteThenFailReadWriter : IUserHardeningWriter
    {
        public Dictionary<string, int?> Values { get; } = [];
        private bool _wrote;

        public bool TryReadUserDword(string id, out bool hadValue, out int? value)
        {
            if (_wrote)
            {
                hadValue = false;
                value = null;
                return false;
            }

            if (Values.TryGetValue(id, out var v) && v.HasValue)
            {
                hadValue = true;
                value = v;
                return true;
            }

            hadValue = false;
            value = null;
            return true;
        }

        public void WriteUserDword(string id, int? value)
        {
            Values[id] = value;
            _wrote = true;
        }
    }

    [Fact]
    public async Task CockpitViewModel_ContextMenuViewModel_And_MainViewModel_Work_EndToEnd()
    {
        Loc.Apply("zh-Hans");
        var scanStub = new StubDefenderScanner();
        var facts = new SecurityFacts
        {
            Antivirus = [new("Windows Defender", AntivirusState.On, true)],
            Defender = new DefenderFacts { Active = true, RealTime = true, Pua = ProtectionMode.On, MapsReporting = 0 },
        };
        var cmSubKey = @"Software\Classes\*\shell\DemoMenu";
        var cmId = ContextMenuPolicy.MakeId(ContextMenuScope.CurrentUser, cmSubKey);
        var cmEntries = new List<ContextMenuEntry>
        {
            new(cmId, "Demo Menu", "DemoMenu", ContextMenuLocation.File, ContextMenuScope.CurrentUser, cmSubKey, @"C:\Apps\Demo.exe", false, false, false),
            new(ContextMenuPolicy.MakeId(ContextMenuScope.Machine, @"Software\Classes\*\shell\open"), "Open", "open", ContextMenuLocation.File, ContextMenuScope.Machine, @"Software\Classes\*\shell\open", @"C:\Windows\notepad.exe", false, true, false),
        };
        var hardeningItems = new List<HardeningItem>
        {
            new(HardeningCatalog.ExplorerExtensions, HardeningScope.CurrentUser, HardeningState.Weak, true, false, false, false, 1),
        };

        var userWriter = new FakeUserHardeningWriter();
        userWriter.Values[HardeningCatalog.ExplorerExtensions] = 1;
        var hEngine = new HardeningEngine(userWriter, new HardeningBackupStore(Path.Combine(_root.FullName, "hbk")), TimeProvider.System);
        var cmWriter = new FakeUserContextMenuWriter();
        cmWriter.Entries[cmSubKey] = new("DemoMenu", "Demo Menu", @"C:\Apps\Demo.exe", false);
        var cmEngine = new ContextMenuEngine(cmWriter, new ContextMenuBackupStore(Path.Combine(_root.FullName, "cmbk")), TimeProvider.System);

        var main = new MainViewModel(
            HealthSnapshot.Sample,
            new AppSettings { Shell = ShellMode.Classic },
            () => { },
            Page.ContextMenu,
            new StubSecurityReader(facts),
            new StubSystemMeter(),
            new ScanSession((_, _) => new ScanSnapshot(Guid.NewGuid(), DateTimeOffset.UtcNow, "u", "v4", ScanStatus.Complete, [], [])),
            defenderScanner: scanStub,
            hardeningReader: new StubHardeningReader(hardeningItems),
            executeUserHardening: hEngine.ExecuteUserChange,
            contextMenuReader: new StubContextMenuReader(cmEntries),
            executeUserContextMenu: cmEngine.ExecuteUserChange);
        try
        {
            Assert.True(main.IsContextMenu);
            Assert.True(main.ShowsThisPc);
            // Classic highlights Leftovers tab when on ContextMenu.
            Assert.True(main.Modules.Single(m => m.Page == Page.Leftovers).IsSelected);

            main.ContextMenu.Search = "Demo";
            var cmRow = Assert.Single(main.ContextMenu.Rows);
            Assert.True(cmRow.CanAct);
            main.ContextMenu.ToggleEntryCommand.Execute(cmRow);
            Assert.True(main.Overlay.IsOpen && main.Overlay.IsConfirm);
            await main.Overlay.ConfirmCommand.ExecuteAsync(null);
            Assert.True(main.Overlay.IsResult && !main.Overlay.IsFailedResult);
            Assert.True(cmWriter.Entries[cmSubKey].HasLegacy);
            main.Overlay.CloseCommand.Execute(null);

            await main.Cockpit.LoadAsync();
            Assert.True(main.Cockpit.CanRunDefenderScan);
            await main.Cockpit.QuickScanCommand.ExecuteAsync(null);
            Assert.Equal(DefenderScanType.Quick, scanStub.LastType);
            Assert.Equal(Loc.Get("DefenderScan_Status_Clean"), main.Cockpit.DefenderScanStatusText);

            var hRow = Assert.Single(main.Cockpit.HardeningItems);
            main.Cockpit.ApplyOrRestoreHardeningCommand.Execute(hRow);
            await main.Overlay.ConfirmCommand.ExecuteAsync(null);
            Assert.Equal(0, userWriter.Values[HardeningCatalog.ExplorerExtensions]);
        }
        finally
        {
            main.Detach();
        }
    }
}
