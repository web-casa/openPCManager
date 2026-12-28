using System.Text;
using System.Text.Json;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Repair;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.SystemClean;
using OpenPCManager.Core.Tools;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class V051HelperAndEnginesTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("opcm-v051-");

    public void Dispose()
    {
        try
        {
            _root.Delete(recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeV051Backend : IHelperBackend
    {
        public string? LastEnvPath { get; private set; }
        public string? LastBackupId { get; private set; }
        public string? LastHostsContent { get; private set; }
        public bool LastAllowCriticalHosts { get; private set; }
        public DefenderPolicyActionKind? LastDefenderAction { get; private set; }
        public string? LastDefenderTarget { get; private set; }
        public int? LastDefenderMode { get; private set; }
        public DefenderExclusionKind? LastDefenderExclusionKind { get; private set; }
        public CancellationToken LastDefenderCancel { get; private set; }

        public (HelperStatus Status, EnvPathRollbackResult Result, string? BackupId) NextEnvApply { get; set; } =
            (HelperStatus.Succeeded, new EnvPathRollbackResult(true, EnvPathScope.Machine, @"C:\Windows\System32"), "envbak01");

        public (HelperStatus Status, EnvPathRollbackResult Result) NextEnvRestore { get; set; } =
            (HelperStatus.Succeeded, new EnvPathRollbackResult(true, EnvPathScope.Machine, @"C:\Windows\System32"));

        public (HelperStatus Status, HostsSaveResult Result) NextHostsSave { get; set; } =
            (HelperStatus.Succeeded, new HostsSaveResult(true, new HostsSnapshotInfo("hosts-20261228-010203-000Z-deadbeef", @"C:\x.bak", DateTimeOffset.UtcNow, 12, "deadbeef"), []));

        public (HelperStatus Status, HostsSaveResult Result) NextHostsRestore { get; set; } =
            (HelperStatus.Succeeded, new HostsSaveResult(true, new HostsSnapshotInfo("hosts-20261228-010204-000Z-cafebabe", @"C:\y.bak", DateTimeOffset.UtcNow, 12, "cafebabe"), []));

        public DefenderPolicyChangeResult NextDefenderResult { get; set; } =
            new(DefenderPolicyChangeStatus.Applied, AsrCatalog.LsassCredentialTheftGuid, "Audit", "Audit", @"C:\ProgramData\openPCManager\DefenderBackups\asr_rule-20261228T010203000Z-12345678.json");

        public (HelperStatus Status, EnvPathRollbackResult Result, string? BackupId) ApplyMachineEnvPath(string newRawPath)
        {
            LastEnvPath = newRawPath;
            return NextEnvApply;
        }

        public (HelperStatus Status, EnvPathRollbackResult Result) RestoreMachineEnvPath(string backupId)
        {
            LastBackupId = backupId;
            return NextEnvRestore;
        }

        public (HelperStatus Status, HostsSaveResult Result) SaveHostsFile(string content, bool allowCriticalDomains)
        {
            LastHostsContent = content;
            LastAllowCriticalHosts = allowCriticalDomains;
            return NextHostsSave;
        }

        public (HelperStatus Status, HostsSaveResult Result) RestoreHostsSnapshot(string snapshotId, bool allowCriticalDomains)
        {
            LastBackupId = snapshotId;
            LastAllowCriticalHosts = allowCriticalDomains;
            return NextHostsRestore;
        }

        public DefenderPolicyChangeResult ApplyDefenderPolicy(
            DefenderPolicyActionKind action,
            string? target,
            int? modeValue,
            DefenderExclusionKind? exclusionKind,
            string? backupId,
            CancellationToken cancel = default)
        {
            LastDefenderAction = action;
            LastDefenderTarget = target;
            LastDefenderMode = modeValue;
            LastDefenderExclusionKind = exclusionKind;
            LastBackupId = backupId;
            LastDefenderCancel = cancel;
            return NextDefenderResult;
        }

        public bool TryFindMachineStartup(StartupSourceKind source, string? valueName, string? taskPath, out StartupEntry? entry) { entry = null; return false; }
        public bool TryReadMachineApprovedBytes(StartupSourceKind source, string valueName, out byte[]? bytes) { bytes = null; return false; }
        public void WriteMachineApprovedBytes(StartupSourceKind source, string valueName, byte[]? bytes) { }
        public bool TryReadMachineTaskEnabled(string taskPath, out bool enabled) { enabled = false; return false; }
        public void WriteMachineTaskEnabled(string taskPath, bool enabled) { }
        public DefenderPuaState ReadDefenderPuaState() => new(true, false, false, ProtectionMode.On);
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

    private sealed class RecordingTransport(bool available = true) : IHelperTransport
    {
        public bool IsAvailable { get; set; } = available;
        public List<HelperRequest> Sent { get; } = [];
        public HelperResponse Send(HelperRequest request, CancellationToken cancel = default)
        {
            Sent.Add(request);
            return new(HelperStatus.Succeeded);
        }
    }

    private sealed class FakeWinGetService : IWinGetService
    {
        public List<(string Action, string Id, bool PkgAgree, bool SrcAgree, CancellationToken Cancel)> Calls { get; } = [];
        public WinGetUpgradeResult NextResult { get; set; } = new(true, "7zip.7zip", 0, "ok", "");

        public WinGetAvailability GetAvailability() => new(WinGetAvailabilityStatus.Available, @"C:\fake\winget.exe");
        public Task<WinGetCheckResult> CheckUpgradesAsync(CancellationToken cancel = default) =>
            Task.FromResult(new WinGetCheckResult(true, [], 0, ""));

        public Task<WinGetUpgradeResult> UpgradePackageAsync(string packageId, CancellationToken cancel = default) =>
            UpgradePackageAsync(packageId, false, false, cancel);

        public Task<WinGetUpgradeResult> UpgradePackageAsync(string packageId, bool acceptPackageAgreements, bool acceptSourceAgreements, CancellationToken cancel = default)
        {
            Calls.Add(("Upgrade", packageId, acceptPackageAgreements, acceptSourceAgreements, cancel));
            return Task.FromResult(NextResult with { PackageId = packageId });
        }

        public Task<WinGetUpgradeResult> InstallPackageAsync(string packageId, bool acceptPackageAgreements = false, bool acceptSourceAgreements = false, CancellationToken cancel = default)
        {
            Calls.Add(("Install", packageId, acceptPackageAgreements, acceptSourceAgreements, cancel));
            return Task.FromResult(NextResult with { PackageId = packageId });
        }
    }

    private sealed class LegacyStubWinGetService : IWinGetService
    {
        public WinGetAvailability GetAvailability() => new(WinGetAvailabilityStatus.Available, @"C:\fake\winget.exe");
        public Task<WinGetCheckResult> CheckUpgradesAsync(CancellationToken cancel = default) =>
            Task.FromResult(new WinGetCheckResult(true, [], 0, ""));
        public Task<WinGetUpgradeResult> UpgradePackageAsync(string packageId, CancellationToken cancel = default) =>
            Task.FromResult(new WinGetUpgradeResult(true, packageId, 0, "upgraded", ""));
    }

    [Fact]
    public void HelperPipeProtocol_MaxMessageBytes_Is256KiB_AndRoundTripsLargeHostsRequest()
    {
        Assert.Equal(256 * 1024, HelperPipeProtocol.MaxMessageBytes);

        var largeHosts = string.Join("\r\n", Enumerable.Range(0, 3500).Select(i => $"127.0.0.1 host-{i:D4}.local"));
        Assert.True(largeHosts.Length > 16 * 1024);
        Assert.True(largeHosts.Length <= HelperRequest.MaxHostsContentChars);

        var req = HelperRequest.SaveHostsFile(largeHosts);
        var bytes = HelperPipeProtocol.SerializeRequest(req);
        Assert.True(bytes.Length > 16 * 1024);
        Assert.True(bytes.Length <= HelperPipeProtocol.MaxMessageBytes);

        var backend = new FakeV051Backend();
        var dispatcher = new HelperDispatcher(backend, TimeProvider.System);
        var resp = dispatcher.DispatchRawJson(bytes);
        Assert.Equal(HelperStatus.Succeeded, resp.Status);
        Assert.Equal(largeHosts, backend.LastHostsContent);

        Assert.Equal(HelperStatus.Rejected, dispatcher.DispatchRawJson(new byte[HelperPipeProtocol.MaxMessageBytes + 1]).Status);
    }

    [Fact]
    public void HelperRequest_Ops18To22_ValidatePositiveAndRejectInvalidOrCrossFieldPayloads()
    {
        // Op 18: ApplyMachineEnvPath
        Assert.True(HelperRequest.ApplyMachineEnvPath(@"C:\Windows\System32;C:\Tools").Validate(out _));
        Assert.True(HelperRequest.ApplyMachineEnvPath(new string('A', HelperRequest.MaxEnvPathChars)).Validate(out _));
        Assert.False(HelperRequest.ApplyMachineEnvPath(new string('A', HelperRequest.MaxEnvPathChars + 1)).Validate(out _));
        Assert.False(HelperRequest.ApplyMachineEnvPath("C:\\Good\0Bad").Validate(out _));
        Assert.False(HelperRequest.ApplyMachineEnvPath("C:\\Good\nBad").Validate(out _));
        Assert.False(HelperRequest.ApplyMachineEnvPath("C:\\Good\tBad").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.ApplyMachineEnvPath, EnvPathValue: null).Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.ApplyMachineEnvPath, EnvPathValue: @"C:\Tools", BackupId: "abc").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.ApplyMachineEnvPath, EnvPathValue: @"C:\Tools", HostsContent: "127.0.0.1 a").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.ApplyMachineEnvPath, EnvPathValue: @"C:\Tools", AllowCriticalHostsDomains: true).Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.ApplyMachineEnvPath, EnvPathValue: @"C:\Tools", ServiceName: "Acme").Validate(out _));

        // Op 19: RestoreMachineEnvPath
        Assert.True(HelperRequest.RestoreMachineEnvPath("abcdef0123456789abcdef0123456789").Validate(out _));
        Assert.False(HelperRequest.RestoreMachineEnvPath("").Validate(out _));
        Assert.False(HelperRequest.RestoreMachineEnvPath("../evil").Validate(out _));
        Assert.False(HelperRequest.RestoreMachineEnvPath(@"a\b").Validate(out _));
        Assert.False(HelperRequest.RestoreMachineEnvPath("a/b").Validate(out _));
        Assert.False(HelperRequest.RestoreMachineEnvPath(".hidden").Validate(out _));
        Assert.False(HelperRequest.RestoreMachineEnvPath("bad.").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.RestoreMachineEnvPath, BackupId: "ok123", EnvPathValue: @"C:\a").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.RestoreMachineEnvPath, BackupId: "ok123", AllowCriticalHostsDomains: true).Validate(out _));

        // Op 20: SaveHostsFile
        Assert.True(HelperRequest.SaveHostsFile("127.0.0.1 localhost\r\n").Validate(out _));
        Assert.True(HelperRequest.SaveHostsFile("127.0.0.1 example.com", allowCriticalDomains: true).Validate(out _));
        Assert.True(HelperRequest.SaveHostsFile(new string('#', HelperRequest.MaxHostsContentChars)).Validate(out _));
        Assert.False(HelperRequest.SaveHostsFile(new string('#', HelperRequest.MaxHostsContentChars + 1)).Validate(out _));
        Assert.False(HelperRequest.SaveHostsFile("127.0.0.1\0localhost").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.SaveHostsFile, HostsContent: null).Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.SaveHostsFile, HostsContent: "x", BackupId: "snap1").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.SaveHostsFile, HostsContent: "x", DefenderAction: DefenderPolicyActionKind.SetCfaMode).Validate(out _));

        // Op 21: RestoreHostsSnapshot
        Assert.True(HelperRequest.RestoreHostsSnapshot("hosts-20261228-010203-000Z-deadbeef").Validate(out _));
        Assert.True(HelperRequest.RestoreHostsSnapshot("hosts-20261228-010203-000Z-deadbeef", allowCriticalDomains: true).Validate(out _));
        Assert.False(HelperRequest.RestoreHostsSnapshot("..\\hosts-bad").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.RestoreHostsSnapshot, BackupId: "hosts-ok", HostsContent: "x").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.RestoreHostsSnapshot, BackupId: "hosts-ok", RepairAction: RepairActionId.DismCheckHealth).Validate(out _));

        // Op 22: ApplyDefenderPolicy — all 8 actions positive
        Assert.True(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.SetAsrRule, target: AsrCatalog.LsassCredentialTheftGuid, modeValue: (int)AsrRuleMode.Audit).Validate(out _));
        Assert.True(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.SetCfaMode, modeValue: (int)CfaMode.AuditMode).Validate(out _));
        Assert.True(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.AddCfaProtectedFolder, target: @"D:\MyDocs").Validate(out _));
        Assert.True(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.RemoveCfaProtectedFolder, target: @"D:\MyDocs").Validate(out _));
        Assert.True(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.AddCfaAllowedApp, target: @"C:\Tools\app.exe").Validate(out _));
        Assert.True(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.RemoveCfaAllowedApp, target: @"C:\Tools\app.exe").Validate(out _));
        Assert.True(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.RemoveExclusion, target: @"C:\Temp", exclusionKind: DefenderExclusionKind.Path).Validate(out _));
        Assert.True(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.RollbackBackup, backupId: "asr_rule-20261228T010203000Z-12345678.json").Validate(out _));

        // Op 22 negatives
        Assert.False(new HelperRequest(HelperOperation.ApplyDefenderPolicy, DefenderAction: (DefenderPolicyActionKind)99).Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.SetAsrRule, target: "not-a-guid", modeValue: 1).Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.SetAsrRule, target: AsrCatalog.LsassCredentialTheftGuid, modeValue: 99).Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.SetAsrRule, target: AsrCatalog.LsassCredentialTheftGuid, modeValue: 1, backupId: "x").Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.SetCfaMode, target: "extra", modeValue: 1).Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.SetCfaMode, modeValue: 99).Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.AddCfaProtectedFolder, target: @"C:\").Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.AddCfaProtectedFolder, target: @"C:\Windows\System32").Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.AddCfaAllowedApp, target: @"C:\Tools\readme.txt").Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.RemoveExclusion, target: @"C:\Temp", exclusionKind: null).Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.RemoveExclusion, target: "bad\nval", exclusionKind: DefenderExclusionKind.Path).Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.RollbackBackup, backupId: @"..\secret.json").Validate(out _));
        Assert.False(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.RollbackBackup, target: "extra", backupId: "valid.json").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.ApplyDefenderPolicy, DefenderAction: DefenderPolicyActionKind.SetCfaMode, DefenderModeValue: 1, AllowCriticalHostsDomains: true).Validate(out _));
    }

    [Fact]
    public void EarlierOperations_RejectAllV051Fields()
    {
        var baseReq = HelperRequest.RunRepairAction(RepairActionId.DismCheckHealth);
        Assert.False((baseReq with { EnvPathValue = @"C:\Tools" }).Validate(out _));
        Assert.False((baseReq with { BackupId = "abc" }).Validate(out _));
        Assert.False((baseReq with { HostsContent = "127.0.0.1 a" }).Validate(out _));
        Assert.False((baseReq with { AllowCriticalHostsDomains = true }).Validate(out _));
        Assert.False((baseReq with { DefenderAction = DefenderPolicyActionKind.SetCfaMode }).Validate(out _));
        Assert.False((baseReq with { DefenderTarget = "x" }).Validate(out _));
        Assert.False((baseReq with { DefenderModeValue = 1 }).Validate(out _));
        Assert.False((baseReq with { DefenderExclusionKind = DefenderExclusionKind.Path }).Validate(out _));

        var puaReq = HelperRequest.EnableDefenderPua();
        Assert.False((puaReq with { EnvPathValue = @"C:\Tools" }).Validate(out _));
        Assert.False((puaReq with { HostsContent = "x" }).Validate(out _));
        Assert.False((puaReq with { BackupId = "abc" }).Validate(out _));
        Assert.False((puaReq with { DefenderAction = DefenderPolicyActionKind.SetCfaMode }).Validate(out _));
        Assert.False((HelperRequest.ReadStorageReliability() with { AllowCriticalHostsDomains = true }).Validate(out _));
        Assert.False((HelperRequest.CleanSystemCache(SystemCacheTargetId.WindowsUpdateDownload) with { DefenderTarget = "x" }).Validate(out _));
        Assert.False((HelperRequest.DisableThirdPartyService("AcmeSvc") with { DefenderExclusionKind = DefenderExclusionKind.Extension }).Validate(out _));
    }

    [Fact]
    public void HelperDispatcher_DispatchesOps18To22_ForwardsCancellation_AndMapsStatuses()
    {
        var backend = new FakeV051Backend();
        var dispatcher = new HelperDispatcher(backend, TimeProvider.System);

        var envApply = dispatcher.Dispatch(HelperRequest.ApplyMachineEnvPath(@"C:\Windows;C:\Tools"));
        Assert.Equal(HelperStatus.Succeeded, envApply.Status);
        Assert.Equal("envbak01", envApply.BackupId);
        Assert.NotNull(envApply.EnvPathResult);

        var envRestore = dispatcher.Dispatch(HelperRequest.RestoreMachineEnvPath("envbak01"));
        Assert.Equal(HelperStatus.Succeeded, envRestore.Status);
        Assert.Equal("envbak01", backend.LastBackupId);

        var hostsSave = dispatcher.Dispatch(HelperRequest.SaveHostsFile("127.0.0.1 local.test", allowCriticalDomains: true));
        Assert.Equal(HelperStatus.Succeeded, hostsSave.Status);
        Assert.True(backend.LastAllowCriticalHosts);
        Assert.Equal("hosts-20261228-010203-000Z-deadbeef", hostsSave.BackupId);

        var hostsRestore = dispatcher.Dispatch(HelperRequest.RestoreHostsSnapshot("hosts-20261228-010203-000Z-deadbeef"));
        Assert.Equal(HelperStatus.Succeeded, hostsRestore.Status);
        Assert.False(backend.LastAllowCriticalHosts);

        using var cts = new CancellationTokenSource();
        var defResp = dispatcher.DispatchCancellable(
            HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.SetAsrRule, AsrCatalog.LsassCredentialTheftGuid, (int)AsrRuleMode.Audit),
            cts.Token);
        Assert.Equal(HelperStatus.Succeeded, defResp.Status);
        Assert.Equal(cts.Token, backend.LastDefenderCancel);
        Assert.Equal("asr_rule-20261228T010203000Z-12345678.json", defResp.BackupId);

        // Status mapping check
        var cases = new (DefenderPolicyChangeStatus Policy, HelperStatus Expected)[]
        {
            (DefenderPolicyChangeStatus.Restored, HelperStatus.Succeeded),
            (DefenderPolicyChangeStatus.AlreadyInState, HelperStatus.AlreadyInState),
            (DefenderPolicyChangeStatus.InvalidInput, HelperStatus.Rejected),
            (DefenderPolicyChangeStatus.AccessDenied, HelperStatus.AccessDenied),
            (DefenderPolicyChangeStatus.TamperProtected, HelperStatus.TamperProtected),
            (DefenderPolicyChangeStatus.VerifyFailed, HelperStatus.VerifyFailed),
            (DefenderPolicyChangeStatus.Unavailable, HelperStatus.NotInstalled),
            (DefenderPolicyChangeStatus.BackupFailed, HelperStatus.Failed),
            (DefenderPolicyChangeStatus.Failed, HelperStatus.Failed),
        };
        foreach (var (policy, expected) in cases)
        {
            backend.NextDefenderResult = new(policy, "target");
            var mapped = dispatcher.Dispatch(HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.SetCfaMode, modeValue: (int)CfaMode.Enabled));
            Assert.Equal(expected, mapped.Status);
        }

        // Unmapped JSON field rejected
        Assert.Equal(HelperStatus.Rejected, dispatcher.DispatchRawJson(Encoding.UTF8.GetBytes("""{"operation":"ApplyMachineEnvPath","envPathValue":"C:\\a","evil":true}""")).Status);
    }

    [Fact]
    public void HelperEngine_Ops18To22_EnforceOneTimeApproval_OperationMatch_AndAvailability()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var gate = new ApprovalGate(clock);
        var transport = new RecordingTransport(available: true);
        var engine = new HelperEngine(transport, null, null, clock);

        // Machine EnvPath
        var envReq = HelperRequest.ApplyMachineEnvPath(@"C:\Tools");
        Assert.True(gate.ProposeHelperAction(envReq));
        var envApproval = gate.ApproveHelperAction(envReq)!;
        Assert.Equal(HelperStatus.Succeeded, engine.ExecuteMachineEnvPathHelper(envApproval, TestContext.Current.CancellationToken).Status);
        Assert.Throws<InvalidOperationException>(() => engine.ExecuteMachineEnvPathHelper(envApproval, TestContext.Current.CancellationToken));

        // Hosts
        var hostsReq = HelperRequest.SaveHostsFile("127.0.0.1 dev.local");
        Assert.True(gate.ProposeHelperAction(hostsReq));
        var hostsApproval = gate.ApproveHelperAction(hostsReq)!;
        Assert.Equal(HelperStatus.Succeeded, engine.ExecuteHostsHelper(hostsApproval, TestContext.Current.CancellationToken).Status);
        Assert.Throws<InvalidOperationException>(() => engine.ExecuteHostsHelper(hostsApproval, TestContext.Current.CancellationToken));

        // Defender policy
        var defReq = HelperRequest.ApplyDefenderPolicy(DefenderPolicyActionKind.SetCfaMode, modeValue: (int)CfaMode.AuditMode);
        Assert.True(gate.ProposeHelperAction(defReq));
        var defApproval = gate.ApproveHelperAction(defReq)!;
        Assert.Equal(HelperStatus.Succeeded, engine.ExecuteDefenderPolicyHelper(defApproval, TestContext.Current.CancellationToken).Status);
        Assert.Throws<InvalidOperationException>(() => engine.ExecuteDefenderPolicyHelper(defApproval, TestContext.Current.CancellationToken));

        // Wrong operation rejected
        Assert.True(gate.ProposeHelperAction(hostsReq));
        Assert.Equal(HelperStatus.Rejected, engine.ExecuteMachineEnvPathHelper(gate.ApproveHelperAction(hostsReq)!, TestContext.Current.CancellationToken).Status);
        Assert.True(gate.ProposeHelperAction(envReq));
        Assert.Equal(HelperStatus.Rejected, engine.ExecuteHostsHelper(gate.ApproveHelperAction(envReq)!, TestContext.Current.CancellationToken).Status);
        Assert.True(gate.ProposeHelperAction(envReq));
        Assert.Equal(HelperStatus.Rejected, engine.ExecuteDefenderPolicyHelper(gate.ApproveHelperAction(envReq)!, TestContext.Current.CancellationToken).Status);

        // Unavailable transport returns NotInstalled
        transport.IsAvailable = false;
        Assert.True(gate.ProposeHelperAction(envReq));
        Assert.Equal(HelperStatus.NotInstalled, engine.ExecuteMachineEnvPathHelper(gate.ApproveHelperAction(envReq)!, TestContext.Current.CancellationToken).Status);
        Assert.True(gate.ProposeHelperAction(hostsReq));
        Assert.Equal(HelperStatus.NotInstalled, engine.ExecuteHostsHelper(gate.ApproveHelperAction(hostsReq)!, TestContext.Current.CancellationToken).Status);
        Assert.True(gate.ProposeHelperAction(defReq));
        Assert.Equal(HelperStatus.NotInstalled, engine.ExecuteDefenderPolicyHelper(gate.ApproveHelperAction(defReq)!, TestContext.Current.CancellationToken).Status);
    }

    [Fact]
    public void WinGetPolicy_BuildInstallArgs_DefaultsToZeroSilentAgreementFlags()
    {
        var defaultArgs = WinGetPolicy.BuildInstallArgs("7zip.7zip");
        Assert.Equal(["install", "--id", "7zip.7zip", "--exact", "--disable-interactivity"], defaultArgs);
        Assert.DoesNotContain("--accept-package-agreements", defaultArgs);
        Assert.DoesNotContain("--accept-source-agreements", defaultArgs);

        var explicitArgs = WinGetPolicy.BuildInstallArgs("7zip.7zip", acceptPackageAgreements: true, acceptSourceAgreements: true);
        Assert.Contains("--accept-package-agreements", explicitArgs);
        Assert.Contains("--accept-source-agreements", explicitArgs);

        Assert.Throws<ArgumentException>(() => WinGetPolicy.BuildInstallArgs("bad;id"));
    }

    [Fact]
    public async Task WinGetActionEngine_EnforcesApproval_RunsInstallAndUpgrade_AndJournals()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var gate = new ApprovalGate(clock);
        var journalDir = Path.Combine(_root.FullName, "winget-journal");
        var journal = new OperationJournal(journalDir);
        var fake = new FakeWinGetService();
        var engine = new WinGetActionEngine(fake, clock, journal);

        // Invalid proposals refused
        Assert.False(gate.ProposeWinGetAction(new WinGetActionRequest(WinGetActionKind.Install, "bad;id", "Bad")));
        Assert.False(gate.ProposeWinGetAction(new WinGetActionRequest(WinGetActionKind.Install, "7zip.7zip", "Bad\nName")));

        // Install without silent flags
        var installReq = new WinGetActionRequest(WinGetActionKind.Install, "7zip.7zip", "7-Zip");
        Assert.True(gate.ProposeWinGetAction(installReq));
        Assert.Null(gate.ApproveWinGetAction(installReq with { AcceptPackageAgreements = true }));

        Assert.True(gate.ProposeWinGetAction(installReq));
        var installApproval = gate.ApproveWinGetAction(installReq)!;
        var installRes = await engine.ExecuteAsync(installApproval, TestContext.Current.CancellationToken);
        Assert.True(installRes.Succeeded);
        Assert.Single(fake.Calls);
        Assert.Equal(("Install", "7zip.7zip", false, false), (fake.Calls[0].Action, fake.Calls[0].Id, fake.Calls[0].PkgAgree, fake.Calls[0].SrcAgree));

        // Replay rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.ExecuteAsync(installApproval, TestContext.Current.CancellationToken));

        // Upgrade with explicit source agreement
        var upgradeReq = new WinGetActionRequest(WinGetActionKind.Upgrade, "Git.Git", "Git", AcceptSourceAgreements: true);
        Assert.True(gate.ProposeWinGetAction(upgradeReq));
        var upgradeRes = await engine.ExecuteAsync(gate.ApproveWinGetAction(upgradeReq)!, TestContext.Current.CancellationToken);
        Assert.True(upgradeRes.Succeeded);
        Assert.Equal(("Upgrade", "Git.Git", false, true), (fake.Calls[1].Action, fake.Calls[1].Id, fake.Calls[1].PkgAgree, fake.Calls[1].SrcAgree));

        var ops = journal.LoadAll();
        Assert.Equal(2, ops.Count);
        Assert.All(ops, op => Assert.Equal(JournalStatus.Completed, op.Status));

        // Legacy stub default InstallPackageAsync does not throw
        var legacy = new LegacyStubWinGetService();
        var unsupported = await ((IWinGetService)legacy).InstallPackageAsync("7zip.7zip", cancel: TestContext.Current.CancellationToken);
        Assert.False(unsupported.Succeeded);
    }

    [Fact]
    public void UserEnvPathEngine_BackupBeforeWrite_ControlCharReject_Rollback_AndCrossScopeReject()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var gate = new ApprovalGate(clock);
        var backupFile = Path.Combine(_root.FullName, "envpath-backups", "user-path-backups.json");
        var journal = new OperationJournal(Path.Combine(_root.FullName, "envpath-journal"));

        var currentUserPath = @"C:\Users\Alice\bin;C:\Tools";
        var writeCount = 0;

        var fakeEnvManager = new EnvPathManager(
            readPath: scope => scope == EnvPathScope.User ? currentUserPath : @"C:\Windows\System32",
            writePath: (scope, value) =>
            {
                Assert.Equal(EnvPathScope.User, scope);
                writeCount++;
                currentUserPath = value;
            },
            clock: () => clock.Now);

        var engine = new UserEnvPathEngine(
            fakeEnvManager,
            writeUserPath: value =>
            {
                writeCount++;
                currentUserPath = value;
            },
            readUserPath: () => currentUserPath,
            backupPath: backupFile,
            clock: clock,
            journal: journal);

        // Validation rejections
        Assert.False(gate.ProposeUserEnvPathChange(new UserEnvPathChangeRequest(null, null)));
        Assert.False(gate.ProposeUserEnvPathChange(new UserEnvPathChangeRequest(@"C:\A", "backup1")));
        Assert.False(gate.ProposeUserEnvPathChange(new UserEnvPathChangeRequest("C:\\Bad\0Path", null)));
        Assert.False(gate.ProposeUserEnvPathChange(new UserEnvPathChangeRequest("C:\\Bad\nPath", null)));
        Assert.False(gate.ProposeUserEnvPathChange(new UserEnvPathChangeRequest(new string('A', UserEnvPathEngine.MaxPathChars + 1), null)));
        Assert.False(gate.ProposeUserEnvPathChange(new UserEnvPathChangeRequest(null, "../evil")));

        // Apply + backup-before-write + read-back verify
        var applyReq = new UserEnvPathChangeRequest(@"C:\Users\Alice\bin", null, "Remove stale tool dir");
        Assert.True(gate.ProposeUserEnvPathChange(applyReq));
        var applyApproval = gate.ApproveUserEnvPathChange(applyReq)!;
        var applyRes = engine.Execute(applyApproval);
        Assert.True(applyRes.Succeeded);
        Assert.False(applyRes.IsRestore);
        Assert.NotNull(applyRes.BackupId);
        Assert.Equal(@"C:\Users\Alice\bin", currentUserPath);
        Assert.Equal(1, writeCount);
        Assert.True(File.Exists(backupFile));

        // Replay rejected
        Assert.Throws<InvalidOperationException>(() => engine.Execute(applyApproval));

        // Rollback round-trip
        var restoreReq = new UserEnvPathChangeRequest(null, applyRes.BackupId);
        Assert.True(gate.ProposeUserEnvPathChange(restoreReq));
        var restoreRes = engine.Execute(gate.ApproveUserEnvPathChange(restoreReq)!);
        Assert.True(restoreRes.Succeeded);
        Assert.True(restoreRes.IsRestore);
        Assert.Equal(@"C:\Users\Alice\bin;C:\Tools", currentUserPath);
        Assert.Equal(2, writeCount);

        // Cross-scope backup record in user backup store rejected without writing
        var machineDoc = new EnvPathBackupStoreDocument(
            EnvPathManager.CurrentSchemaVersion,
            [new EnvPathBackupRecord(EnvPathManager.CurrentSchemaVersion, "machrec01", EnvPathScope.Machine, @"C:\Windows", clock.Now)]);
        var mixedBackupFile = Path.Combine(_root.FullName, "mixed-backups.json");
        File.WriteAllText(mixedBackupFile, JsonSerializer.Serialize(machineDoc));
        var mixedEngine = new UserEnvPathEngine(
            fakeEnvManager,
            writeUserPath: _ => writeCount++,
            readUserPath: () => currentUserPath,
            backupPath: mixedBackupFile,
            clock: clock);
        var crossReq = new UserEnvPathChangeRequest(null, "machrec01");
        Assert.True(gate.ProposeUserEnvPathChange(crossReq));
        var crossRes = mixedEngine.Execute(gate.ApproveUserEnvPathChange(crossReq)!);
        Assert.False(crossRes.Succeeded);
        Assert.Equal(2, writeCount);

        // Corrupt backup file blocks write (backup-before-write guarantee)
        var corruptFile = Path.Combine(_root.FullName, "corrupt-backups.json");
        File.WriteAllText(corruptFile, "{ not valid json");
        var corruptEngine = new UserEnvPathEngine(
            fakeEnvManager,
            writeUserPath: _ => writeCount++,
            readUserPath: () => currentUserPath,
            backupPath: corruptFile,
            clock: clock);
        Assert.True(gate.ProposeUserEnvPathChange(applyReq));
        var corruptRes = corruptEngine.Execute(gate.ApproveUserEnvPathChange(applyReq)!);
        Assert.False(corruptRes.Succeeded);
        Assert.Equal(2, writeCount);

        Assert.Equal(2, journal.LoadAll().Count);
    }
}
