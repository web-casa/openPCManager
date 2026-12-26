using System.Security.Principal;
using System.Text;
using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

/// <summary>
/// Stage 4 Milestone 2 unit tests for Helper protocol/dispatcher, Defender PUA backup/restore,
/// InstallLayout checks, machine startup routing, and elevation awareness. Strictly uses
/// in-memory fakes and throwaway temp folders: zero writes to real host settings.
/// </summary>
public sealed class Stage4HelperPuaTests
{
    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeHelperBackend : IHelperBackend
    {
        public List<StartupEntry> MachineEntries { get; } = [];
        public Dictionary<(StartupSourceKind, string), byte[]> MachineApproved { get; } = [];
        public Dictionary<string, bool> MachineTasks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public DefenderPuaState PuaState { get; set; } = new(true, false, false, ProtectionMode.Off);
        public DefenderPuaBackupRecord? TrustedPuaBackup { get; set; }
        public Dictionary<string, StartupBackupRecord> TrustedStartupBackups { get; } = new(StringComparer.Ordinal);
        public bool FailPuaBackupSave { get; set; }
        public bool FailStartupBackupSave { get; set; }
        public bool FailPuaSet { get; set; }
        public int PuaSetError { get; set; }
        public bool FailNextVerify { get; set; }
        public bool IgnorePuaWrite { get; set; }
        public int WriteCalls { get; private set; }

        public bool TryFindMachineStartup(StartupSourceKind source, string? valueName, string? taskPath, out StartupEntry? entry)
        {
            entry = MachineEntries.FirstOrDefault(e =>
                e.Source == source
                && (StartupPolicy.IsMachineRegistryOrFolder(source)
                    ? string.Equals(e.ValueName, valueName, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(e.TaskPath, taskPath, StringComparison.OrdinalIgnoreCase)));
            return entry is not null;
        }

        public bool TryReadMachineApprovedBytes(StartupSourceKind source, string valueName, out byte[]? bytes)
        {
            if (FailNextVerify)
            {
                bytes = null;
                return false;
            }

            if (MachineApproved.TryGetValue((source, valueName), out var existing))
            {
                bytes = [.. existing];
                return true;
            }

            bytes = null;
            return false;
        }

        public void WriteMachineApprovedBytes(StartupSourceKind source, string valueName, byte[]? bytes)
        {
            WriteCalls++;
            if (bytes is null)
            {
                MachineApproved.Remove((source, valueName));
            }
            else
            {
                MachineApproved[(source, valueName)] = [.. bytes];
            }

            var idx = MachineEntries.FindIndex(e => e.Source == source && e.ValueName == valueName);
            if (idx >= 0)
            {
                MachineEntries[idx] = MachineEntries[idx] with { State = StartupPolicy.ParseApprovedState(bytes) };
            }
        }

        public bool TryReadMachineTaskEnabled(string taskPath, out bool enabled)
        {
            if (FailNextVerify)
            {
                enabled = false;
                return false;
            }

            return MachineTasks.TryGetValue(taskPath, out enabled);
        }

        public void WriteMachineTaskEnabled(string taskPath, bool enabled)
        {
            WriteCalls++;
            MachineTasks[taskPath] = enabled;
            var idx = MachineEntries.FindIndex(e => string.Equals(e.TaskPath, taskPath, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                MachineEntries[idx] = MachineEntries[idx] with { State = enabled ? StartupEntryState.Enabled : StartupEntryState.Disabled };
            }
        }

        public DefenderPuaState ReadDefenderPuaState() => PuaState;

        public bool TrySetDefenderPua(ProtectionMode target, out int errorCode)
        {
            WriteCalls++;
            if (FailPuaSet)
            {
                errorCode = PuaSetError;
                return false;
            }

            if (!IgnorePuaWrite)
            {
                PuaState = PuaState with { CurrentMode = target };
            }

            errorCode = 0;
            return true;
        }

        public bool SaveOriginalPuaBackupIfAbsent(ProtectionMode originalMode, DateTimeOffset recordedAt)
        {
            if (FailPuaBackupSave)
            {
                throw new IOException("Simulated admin backup failure.");
            }

            if (TrustedPuaBackup is not null)
            {
                return false;
            }

            TrustedPuaBackup = new DefenderPuaBackupRecord(originalMode, recordedAt);
            return true;
        }

        public DefenderPuaBackupRecord? LoadTrustedPuaBackup() => TrustedPuaBackup;

        public void DeleteTrustedPuaBackup() => TrustedPuaBackup = null;

        public bool SaveTrustedStartupBackupIfAbsent(StartupBackupRecord record)
        {
            if (FailStartupBackupSave)
            {
                throw new IOException("Simulated admin startup backup failure.");
            }

            return TrustedStartupBackups.TryAdd(record.EntryId, record);
        }

        public StartupBackupRecord? LoadTrustedStartupBackup(string entryId) =>
            TrustedStartupBackups.TryGetValue(entryId, out var rec) ? rec : null;

        public void DeleteTrustedStartupBackup(string entryId) => TrustedStartupBackups.Remove(entryId);

        public bool TryFindMachineLeftover(LeftoverKind kind, string? registrySubKey, string? valueName, string? taskPath, string? serviceName, out LeftoverItem? item)
        {
            item = null;
            return false;
        }

        public TargetCheckOutcome VerifyMachineLeftoverTargetMissing(LeftoverItem item) => TargetCheckOutcome.Indeterminate;
        public bool TrySnapshotMachineKey(string subKey, out RegistryKeySnapshot? snapshot) { snapshot = null; return false; }
        public bool TrySnapshotMachineRunValue(string subKey, string valueName, out RegistryValueSnapshot? snapshot) { snapshot = null; return false; }
        public bool MachineKeyExists(string subKey) => false;
        public bool MachineRunValueExists(string subKey, string valueName) => false;
        public void DeleteMachineKeyTree(string subKey) { }
        public void DeleteMachineRunValue(string subKey, string valueName) { }
        public void RestoreMachineKey(string subKey, RegistryKeySnapshot snapshot) { }
        public void RestoreMachineRunValue(string subKey, RegistryValueSnapshot snapshot) { }
        public bool TryReadServiceConfig(string serviceName, out int serviceType, out int startValue, out int? delayedAutoStart)
        {
            serviceType = 0;
            startValue = 0;
            delayedAutoStart = null;
            return false;
        }
        public void WriteServiceStartConfig(string serviceName, int startValue, int? delayedAutoStart, bool updateDelayedAutoStart = false) { }
        public bool SaveTrustedLeftoverBackupIfAbsent(LeftoverBackupRecord record) => false;
        public LeftoverBackupRecord? LoadTrustedLeftoverBackup(string leftoverId) => null;
        public void DeleteTrustedLeftoverBackup(string leftoverId) { }
    }

    private sealed class FakeTransport(bool available, Func<HelperRequest, HelperResponse> handler) : IHelperTransport
    {
        public bool IsAvailable { get; } = available;
        public List<HelperRequest> Sent { get; } = [];
        public HelperResponse Send(HelperRequest request, CancellationToken cancel = default)
        {
            Sent.Add(request);
            return handler(request);
        }
    }

    private sealed class StubSecurityReader(SecurityFacts facts) : ISecurityReader
    {
        public SecurityFacts Read() => facts;
    }

    private sealed class StubSystemMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(0, 1, 2, 1, 2, 0, 0);
    }

    private sealed class StubStartupReader(IReadOnlyList<StartupEntry> entries) : IStartupReader
    {
        public IReadOnlyList<StartupEntry> ListAll() => entries;
    }

    [Fact]
    public void Dispatcher_Rejects_UnknownOps_UnmappedFields_Oversize_Hkcu_And_Protected()
    {
        var backend = new FakeHelperBackend();
        var protectedEntry = new StartupEntry(
            StartupPolicy.MakeId(StartupSourceKind.RegistryMachineRun, @"HKLM\Run", "SecurityHealth"),
            "SecurityHealth",
            @"C:\Windows\System32\SecurityHealthSystray.exe",
            StartupSourceKind.RegistryMachineRun,
            StartupScope.Machine,
            StartupEntryState.Enabled,
            IsProtected: true,
            RequiresElevation: true,
            @"HKLM\Run",
            "SecurityHealth");
        backend.MachineEntries.Add(protectedEntry);
        var dispatcher = new HelperDispatcher(backend, TimeProvider.System);

        // Unknown operation / unmapped field / integer enum / uninstaller-like payload
        Assert.Equal(HelperStatus.Rejected, dispatcher.DispatchRawJson(Encoding.UTF8.GetBytes("""{"operation":"RunUninstaller"}""")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.DispatchRawJson(Encoding.UTF8.GetBytes("""{"operation":1}""")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.DispatchRawJson(Encoding.UTF8.GetBytes("""{"operation":"EnableDefenderPua","extra":"evil"}""")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.DispatchRawJson(new byte[HelperPipeProtocol.MaxMessageBytes + 1]).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.DispatchRawJson([]).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest((HelperOperation)99)).Status);

        // HKCU & current-user sources strictly rejected
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.DisableMachineStartup, StartupSourceKind.RegistryCurrentUserRun, ValueName: "App")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.DisableMachineStartup, StartupSourceKind.StartupFolderCurrentUser, ValueName: "App.lnk")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.DisableMachineStartup, StartupSourceKind.ScheduledTaskCurrentUser, TaskPath: @"\MyTask")).Status);

        // System task paths & desktop.ini rejected
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.DisableMachineStartup, StartupSourceKind.ScheduledTaskMachine, TaskPath: @"\Microsoft\Windows\SomeTask")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.DisableMachineStartup, StartupSourceKind.ScheduledTaskMachine, TaskPath: @"\Foo\..\Microsoft\Windows\Bar")).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(HelperOperation.DisableMachineStartup, StartupSourceKind.StartupFolderMachine, ValueName: "desktop.ini")).Status);

        // Protected & missing entries
        Assert.Equal(HelperStatus.Protected, dispatcher.Dispatch(HelperRequest.DisableMachineStartup(protectedEntry)).Status);
        Assert.Equal(HelperStatus.NotFound, dispatcher.Dispatch(new HelperRequest(HelperOperation.DisableMachineStartup, StartupSourceKind.RegistryMachineRun, ValueName: "MissingApp")).Status);

        // Zero writes performed
        Assert.Equal(0, backend.WriteCalls);
    }

    [Fact]
    public void Dispatcher_Disables_Verifies_And_Restores_All_Machine_Startup_Kinds()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 27, 8, 0, 0, TimeSpan.Zero));
        var backend = new FakeHelperBackend();
        var run64 = new StartupEntry(
            StartupPolicy.MakeId(StartupSourceKind.RegistryMachineRun, @"HKLM\Run", "Contoso64"),
            "Contoso64", @"C:\Apps\Contoso64.exe",
            StartupSourceKind.RegistryMachineRun, StartupScope.Machine, StartupEntryState.Enabled, false, true, @"HKLM\Run", "Contoso64");
        var run32 = new StartupEntry(
            StartupPolicy.MakeId(StartupSourceKind.RegistryMachineRun32, @"HKLM\WOW6432Node\Run", "Contoso32"),
            "Contoso32", @"C:\Apps32\Contoso32.exe",
            StartupSourceKind.RegistryMachineRun32, StartupScope.Machine, StartupEntryState.Enabled, false, true, @"HKLM\WOW6432Node\Run", "Contoso32");
        var folder = new StartupEntry(
            StartupPolicy.MakeId(StartupSourceKind.StartupFolderMachine, @"C:\ProgramData\Startup", "Helper.lnk"),
            "Helper", @"C:\ProgramData\Startup\Helper.lnk",
            StartupSourceKind.StartupFolderMachine, StartupScope.Machine, StartupEntryState.Enabled, false, true, @"C:\ProgramData\Startup", "Helper.lnk");
        var task = new StartupEntry(
            StartupPolicy.MakeId(StartupSourceKind.ScheduledTaskMachine, @"\Vendor", "Agent"),
            "Agent", @"\Vendor\Agent",
            StartupSourceKind.ScheduledTaskMachine, StartupScope.Machine, StartupEntryState.Enabled, false, true, @"\Vendor", "Agent", @"\Vendor\Agent");

        backend.MachineEntries.AddRange([run64, run32, folder, task]);
        var priorBytes = StartupPolicy.BuildEnabledApprovedBytes();
        priorBytes[2] = 0x5A; // Verify exact original bytes are restored for Run32.
        backend.MachineApproved[(StartupSourceKind.RegistryMachineRun32, "Contoso32")] = [.. priorBytes];
        backend.MachineTasks[@"\Vendor\Agent"] = true;

        var dispatcher = new HelperDispatcher(backend, clock);

        // Verify admin-trusted startup backup failure aborts before touching HKLM
        backend.FailStartupBackupSave = true;
        var beforeCalls = backend.WriteCalls;
        Assert.Equal(HelperStatus.Failed, dispatcher.Dispatch(HelperRequest.DisableMachineStartup(run64)).Status);
        Assert.Equal(beforeCalls, backend.WriteCalls);
        backend.FailStartupBackupSave = false;

        // Client-supplied restore bytes/state are strictly rejected on the wire
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(
            HelperOperation.RestoreMachineStartup, StartupSourceKind.RegistryMachineRun32,
            ValueName: "Contoso32", HadPriorApprovedValue: true,
            PriorApprovedBase64: Convert.ToBase64String(priorBytes))).Status);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(new HelperRequest(
            HelperOperation.RestoreMachineStartup, StartupSourceKind.ScheduledTaskMachine,
            TaskPath: @"\Vendor\Agent", PriorTaskEnabled: true)).Status);

        // Disable all 4 (helper records original state into admin-trusted backup store)
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.DisableMachineStartup(run64)).Status);
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.DisableMachineStartup(run32)).Status);
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.DisableMachineStartup(folder)).Status);
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.DisableMachineStartup(task)).Status);

        Assert.Equal(HelperStatus.AlreadyInState, dispatcher.Dispatch(HelperRequest.DisableMachineStartup(run64)).Status);
        Assert.False(backend.MachineTasks[@"\Vendor\Agent"]);
        Assert.Equal(4, backend.TrustedStartupBackups.Count);

        // Restore exact originals solely from admin-trusted backups
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RestoreMachineStartup(run64)).Status);
        Assert.False(backend.MachineApproved.ContainsKey((StartupSourceKind.RegistryMachineRun, "Contoso64")));

        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RestoreMachineStartup(run32)).Status);
        Assert.Equal(priorBytes, backend.MachineApproved[(StartupSourceKind.RegistryMachineRun32, "Contoso32")]);

        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RestoreMachineStartup(folder)).Status);
        Assert.False(backend.MachineApproved.ContainsKey((StartupSourceKind.StartupFolderMachine, "Helper.lnk")));

        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.RestoreMachineStartup(task)).Status);
        Assert.True(backend.MachineTasks[@"\Vendor\Agent"]);
        Assert.Empty(backend.TrustedStartupBackups);

        // VerifyFailed when read-back cannot confirm state (and freshly created backup is rolled back)
        backend.FailNextVerify = true;
        Assert.Equal(HelperStatus.VerifyFailed, dispatcher.Dispatch(HelperRequest.DisableMachineStartup(run64)).Status);
        Assert.False(backend.TrustedStartupBackups.ContainsKey(run64.Id));
    }

    [Fact]
    public void Dispatcher_Handles_DefenderPua_States_And_TamperProtection()
    {
        var backend = new FakeHelperBackend();
        var dispatcher = new HelperDispatcher(backend, TimeProvider.System);

        // Third-party AV blocks PUA changes
        backend.PuaState = new(true, true, false, ProtectionMode.Off);
        Assert.Equal(HelperStatus.ThirdPartyAntivirusActive, dispatcher.Dispatch(HelperRequest.EnableDefenderPua()).Status);

        // Inactive Defender blocks PUA changes
        backend.PuaState = new(false, false, false, ProtectionMode.Off);
        Assert.Equal(HelperStatus.DefenderInactive, dispatcher.Dispatch(HelperRequest.EnableDefenderPua()).Status);

        // Audit -> On -> Audit exact round-trip with admin-trusted backup enforcement
        backend.PuaState = new(true, false, false, ProtectionMode.Audit);
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(HelperRequest.RestoreDefenderPua(ProtectionMode.Off)).Status);
        Assert.Equal(ProtectionMode.Audit, backend.PuaState.CurrentMode);

        // Backup failure aborts before touching Defender
        backend.FailPuaBackupSave = true;
        var beforeCalls = backend.WriteCalls;
        Assert.Equal(HelperStatus.Failed, dispatcher.Dispatch(HelperRequest.EnableDefenderPua()).Status);
        Assert.Equal(beforeCalls, backend.WriteCalls);
        backend.FailPuaBackupSave = false;

        var enableResp = dispatcher.Dispatch(HelperRequest.EnableDefenderPua());
        Assert.Equal(HelperStatus.Succeeded, enableResp.Status);
        Assert.Equal(ProtectionMode.Audit, enableResp.PriorPuaMode);
        Assert.Equal(ProtectionMode.On, enableResp.ActualPuaMode);
        Assert.Equal(ProtectionMode.Audit, backend.TrustedPuaBackup?.OriginalMode);

        // Restore with mismatched mode is strictly rejected and keeps backup intact
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(HelperRequest.RestoreDefenderPua(ProtectionMode.Off)).Status);
        Assert.Equal(ProtectionMode.On, backend.PuaState.CurrentMode);
        Assert.Equal(ProtectionMode.Audit, backend.TrustedPuaBackup?.OriginalMode);

        var restoreResp = dispatcher.Dispatch(HelperRequest.RestoreDefenderPua(ProtectionMode.Audit));
        Assert.Equal(HelperStatus.Succeeded, restoreResp.Status);
        Assert.Equal(ProtectionMode.Audit, backend.PuaState.CurrentMode);
        Assert.Null(backend.TrustedPuaBackup);

        // Tamper Protection blocking enable is honestly reported and rolls back newly created trusted backup
        backend.PuaState = new(true, false, true, ProtectionMode.Off);
        backend.FailPuaSet = true;
        backend.PuaSetError = -2147024891;
        var tamperResp = dispatcher.Dispatch(HelperRequest.EnableDefenderPua());
        Assert.Equal(HelperStatus.TamperProtected, tamperResp.Status);
        Assert.Equal(true, tamperResp.TamperProtected);
        Assert.Equal(ProtectionMode.Off, tamperResp.ActualPuaMode);
        Assert.Null(backend.TrustedPuaBackup);

        // Tamper Protection blocking restore preserves trusted backup
        backend.FailPuaSet = false;
        Assert.Equal(HelperStatus.Succeeded, dispatcher.Dispatch(HelperRequest.EnableDefenderPua()).Status);
        Assert.Equal(ProtectionMode.Off, backend.TrustedPuaBackup?.OriginalMode);
        backend.FailPuaSet = true;
        Assert.Equal(HelperStatus.TamperProtected, dispatcher.Dispatch(HelperRequest.RestoreDefenderPua(ProtectionMode.Off)).Status);
        Assert.Equal(ProtectionMode.Off, backend.TrustedPuaBackup?.OriginalMode);
    }

    [Fact]
    public void HelperEngine_Enforces_SingleUse_Expiry_And_PortableRefusal()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var gate = new ApprovalGate(clock, TimeSpan.FromMinutes(5));

        // Portable build (transport unavailable) never sends
        var unavailableTransport = new FakeTransport(false, _ => new(HelperStatus.Succeeded));
        var portableEngine = new HelperEngine(unavailableTransport, null, null, clock);
        var req = HelperRequest.EnableDefenderPua();
        Assert.True(gate.ProposeHelperAction(req));
        var approval = gate.ApproveHelperAction(req)!;
        Assert.Equal(HelperStatus.NotInstalled, portableEngine.ExecutePuaChange(approval, ProtectionMode.Off, ct).Status);
        Assert.Empty(unavailableTransport.Sent);

        // Single-use enforcement
        Assert.Throws<InvalidOperationException>(() => portableEngine.ExecutePuaChange(approval, ProtectionMode.Off, ct));

        // Installed transport forwards valid single-use PUA request directly to elevated helper
        var liveTransport = new FakeTransport(true, _ => new(HelperStatus.Succeeded, ActualPuaMode: ProtectionMode.On));
        var engine = new HelperEngine(liveTransport, null, null, clock);
        Assert.True(gate.ProposeHelperAction(req));
        Assert.Equal(HelperStatus.Succeeded, engine.ExecutePuaChange(gate.ApproveHelperAction(req)!, ProtectionMode.Audit, ct).Status);
        Assert.Single(liveTransport.Sent);

        // Expired approval rejected
        Assert.True(gate.ProposeHelperAction(req));
        var expiring = gate.ApproveHelperAction(req)!;
        clock.Now += TimeSpan.FromMinutes(10);
        Assert.Throws<InvalidOperationException>(() => engine.ExecutePuaChange(expiring, ProtectionMode.Off, ct));
    }

    [Fact]
    public void AdminSecurityPolicy_And_TaskSddl_Checks_Enforce_FailClosed_Boundaries()
    {
        // Admin-only writable SDDL checks
        Assert.True(AdminSecurityPolicy.IsAdminOnlyWritableSddl("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FR;;;BU)"));
        Assert.True(AdminSecurityPolicy.IsAdminOnlyWritableSddl("O:SYD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FR;;;BU)"));
        Assert.False(AdminSecurityPolicy.IsAdminOnlyWritableSddl("O:BUD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FR;;;BU)"));
        Assert.False(AdminSecurityPolicy.IsAdminOnlyWritableSddl("O:BAD:(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FR;;;BU)"));
        Assert.True(AdminSecurityPolicy.IsAdminOnlyWritableSddl("O:BAG:SYD:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)(A;ID;FR;;;BU)", requireProtectedDacl: false));
        Assert.False(AdminSecurityPolicy.IsAdminOnlyWritableSddl("O:BAG:SYD:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)(A;ID;FW;;;BU)", requireProtectedDacl: false));
        Assert.False(AdminSecurityPolicy.IsAdminOnlyWritableSddl("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FW;;;BU)"));
        Assert.False(AdminSecurityPolicy.IsAdminOnlyWritableSddl("not-sddl"));

        // Task SDDL checks
        var userSid = new SecurityIdentifier("S-1-5-21-1000-1000-1000-1001");
        var usersGroup = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var groups = new HashSet<SecurityIdentifier> { usersGroup };

        Assert.False(StartupManager.IsTaskSecurityDescriptorWritableByUser("O:SYD:(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;BU)", userSid, groups));
        Assert.True(StartupManager.IsTaskSecurityDescriptorWritableByUser($"O:{userSid.Value}D:(A;;FA;;;SY)(A;;FA;;;{userSid.Value})", userSid, groups));
        Assert.False(StartupManager.IsTaskSecurityDescriptorWritableByUser($"O:{userSid.Value}D:(D;;GW;;;{userSid.Value})(A;;FA;;;{userSid.Value})", userSid, groups));
        Assert.True(StartupManager.IsTaskSecurityDescriptorWritableByUser($"O:SYD:(A;;FA;;;SY)(A;;FW;;;{userSid.Value})", userSid, groups));
        Assert.False(StartupManager.IsTaskSecurityDescriptorWritableByUser(null, userSid, groups));
    }

    [Fact]
    public void InstallLayout_And_PipeProtocol_Validate_Strict_Paths_And_Framing()
    {
        var pf = @"C:\Program Files";
        var validApp = @"C:\Program Files\openPCManager\openPCManager.exe";
        var validHelper = @"C:\Program Files\openPCManager\OpenPCManager.Helper.exe";
        var portableApp = @"C:\Users\Alice\Downloads\openPCManager\openPCManager.exe";
        string? Canon(string p) => Path.GetFullPath(p);

        Assert.True(InstallLayout.IsTrustedInstalledHelperPath(validHelper, pf, Canon, _ => false));
        Assert.False(InstallLayout.IsTrustedInstalledHelperPath(validHelper, pf, Canon, p => p.Contains("openPCManager")));
        Assert.False(InstallLayout.IsTrustedInstalledHelperPath(@"C:\Temp\OpenPCManager.Helper.exe", pf, Canon, _ => false));
        Assert.True(InstallLayout.IsTrustedInstalledAppPath(validApp, pf, Canon, _ => false));
        Assert.False(InstallLayout.IsTrustedInstalledAppPath(portableApp, pf, Canon, _ => false));
        Assert.False(InstallLayout.IsTrustedInstalledAppPath(validApp, pf, Canon, p => p.Contains("openPCManager")));
        Assert.Equal(validHelper, InstallLayout.ResolveInstalledHelper(validApp, pf, Canon, _ => false, _ => true));
        Assert.Null(InstallLayout.ResolveInstalledHelper(portableApp, pf, Canon, _ => false, _ => true));
        Assert.Null(InstallLayout.ResolveInstalledHelper(validApp, pf, Canon, _ => false, _ => false));

        // Verify HelperEngine refuses mismatched entry vs approved request and forwards valid requests
        // (authoritative backup lives in elevated helper's %ProgramData%\openPCManager\startup-backups).
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var gate = new ApprovalGate(clock);
        var entryA = new StartupEntry(
            StartupPolicy.MakeId(StartupSourceKind.RegistryMachineRun, @"HKLM\Run", "AppA"),
            "AppA", @"C:\Apps\A.exe", StartupSourceKind.RegistryMachineRun, StartupScope.Machine,
            StartupEntryState.Enabled, false, true, @"HKLM\Run", "AppA");
        var entryB = new StartupEntry(
            StartupPolicy.MakeId(StartupSourceKind.RegistryMachineRun, @"HKLM\Run", "AppB"),
            "AppB", @"C:\Apps\B.exe", StartupSourceKind.RegistryMachineRun, StartupScope.Machine,
            StartupEntryState.Enabled, false, true, @"HKLM\Run", "AppB");

        var failTransport = new FakeTransport(true, _ => new(HelperStatus.AccessDenied));
        var engine = new HelperEngine(failTransport, null, null, clock);

        var reqA = HelperRequest.DisableMachineStartup(entryA);
        Assert.True(gate.ProposeHelperAction(reqA));
        Assert.Equal(HelperStatus.Rejected, engine.ExecuteMachineStartupChange(
            gate.ApproveHelperAction(reqA)!, entryB, (_, _) => (false, null), _ => (false, false), ct).Status);
        Assert.Empty(failTransport.Sent);

        Assert.True(gate.ProposeHelperAction(reqA));
        Assert.Equal(HelperStatus.AccessDenied, engine.ExecuteMachineStartupChange(
            gate.ApproveHelperAction(reqA)!, entryA, (_, _) => (false, null), _ => (false, false), ct).Status);
        Assert.Single(failTransport.Sent);

        var pipe = HelperPipeProtocol.CreatePipeName();
        Assert.True(HelperPipeProtocol.IsValidPipeName(pipe));
        Assert.False(HelperPipeProtocol.IsValidPipeName("openpcmanager-helper-INVALID"));
        Assert.False(HelperPipeProtocol.IsValidPipeName(@"..\evil"));

        using var ms = new MemoryStream();
        var serialized = HelperPipeProtocol.SerializeRequest(HelperRequest.EnableDefenderPua());
        HelperPipeProtocol.WriteFramed(ms, serialized);
        ms.Position = 0;
        Assert.Equal(serialized, HelperPipeProtocol.ReadFramed(ms));
    }

    [Fact]
    public async Task ViewModels_Wire_Pua_MachineStartup_And_ElevatedUninstallBlock()
    {
        Loc.Apply("zh-Hans");
        var overlay = new OverlayViewModel();

        // Cockpit: portable build shows installed-only hint and no toggle action
        var offFacts = new SecurityFacts
        {
            Antivirus = [new("Windows Defender", AntivirusState.On, true)],
            Defender = new DefenderFacts { Active = true, RealTime = true, Pua = ProtectionMode.Off },
        };
        var portableCockpit = new CockpitViewModel(new StubSecurityReader(offFacts), new StubSystemMeter(), overlay, isInstalledBuild: false);
        await portableCockpit.LoadAsync();
        var portablePua = Assert.Single(portableCockpit.Problems, c => c.Check.Id == "pua");
        Assert.False(portablePua.HasPuaAction);
        Assert.True(portablePua.HasPuaHint);

        // Cockpit: third-party AV hides both action and hint
        var thirdPartyFacts = new SecurityFacts
        {
            Antivirus = [new("OtherAV", AntivirusState.On, true)],
            Defender = new DefenderFacts { Active = false, Pua = ProtectionMode.Off },
        };
        var thirdPartyCockpit = new CockpitViewModel(new StubSecurityReader(thirdPartyFacts), new StubSystemMeter(), overlay,
            executePua: (_, _, _) => new(HelperStatus.Succeeded), isInstalledBuild: true);
        await thirdPartyCockpit.LoadAsync();
        Assert.DoesNotContain(thirdPartyCockpit.Checks, c => c.Check.Id == "pua" && (c.HasPuaAction || c.HasPuaHint));

        // Cockpit: installed build offers Enable -> routes through Overlay
        var installedCockpit = new CockpitViewModel(new StubSecurityReader(offFacts), new StubSystemMeter(), overlay,
            executePua: (_, _, _) => new(HelperStatus.Succeeded, ActualPuaMode: ProtectionMode.On), isInstalledBuild: true);
        await installedCockpit.LoadAsync();
        var installedPua = Assert.Single(installedCockpit.Problems, c => c.Check.Id == "pua");
        Assert.True(installedPua.HasPuaAction);
        installedCockpit.TogglePuaCommand.Execute(null);
        Assert.True(overlay.IsOpen);
        overlay.CloseCommand.Execute(null);

        // Startup: portable puts machine entry in ReadOnly; installed puts non-protected machine entry in MachineItems
        var machineEntry = new StartupEntry(
            StartupPolicy.MakeId(StartupSourceKind.RegistryMachineRun, @"HKLM\Run", "VendorTool"),
            "VendorTool", @"C:\Program Files\Vendor\Tool.exe",
            StartupSourceKind.RegistryMachineRun, StartupScope.Machine, StartupEntryState.Enabled, false, true, @"HKLM\Run", "VendorTool");
        var portableStartup = new StartupViewModel(
            overlay,
            new StubStartupReader([machineEntry]),
            (_, _) => new(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 0, 0, 0, []));
        Assert.Empty(portableStartup.MachineItems);
        Assert.Single(portableStartup.ReadOnly);

        var installedStartup = new StartupViewModel(
            overlay,
            new StubStartupReader([machineEntry]),
            (_, _) => new(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 0, 0, 0, []),
            (_, _, _) => new(HelperStatus.Succeeded));
        Assert.Single(installedStartup.MachineItems);
        Assert.Empty(installedStartup.ReadOnly);

        // Elevated mode disables UninstallViewModel and surfaces IsElevated
        var uninstall = new UninstallViewModel(overlay, isElevated: true);
        Assert.True(uninstall.IsElevated);
        Assert.False(uninstall.UninstallCommand.CanExecute(uninstall.Rows[0]));
        uninstall.UninstallCommand.Execute(uninstall.Rows[0]);
        Assert.False(overlay.IsOpen);

        var main = new MainViewModel(
            HealthSnapshot.Sample,
            new AppSettings { Shell = ShellMode.Simple },
            () => { },
            Page.Home,
            new StubSecurityReader(offFacts),
            new StubSystemMeter(),
            new ScanSession((_, _) => new ScanSnapshot(Guid.NewGuid(), DateTimeOffset.UtcNow, "u", "v1", ScanStatus.Complete, [], [])),
            runtimeEnv: new AppRuntimeEnvironment(IsElevated: true, IsInstalledBuild: false, HelperPath: null));
        Assert.True(main.IsElevated);
        Assert.True(main.Uninstall.IsElevated);
    }
}
