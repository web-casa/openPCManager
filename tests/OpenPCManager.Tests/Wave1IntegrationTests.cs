using System.Text.Json;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Cli;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Services;
using OpenPCManager.Core.Startup;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave1IntegrationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("opcm-w1-int-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void AppSettings_DesktopMonitor_DefaultsOff_AndSanitizes()
    {
        var defaults = new AppSettings();
        Assert.False(defaults.DesktopMonitor.Enabled);
        Assert.False(defaults.DesktopMonitor.TopMost);

        defaults.DesktopMonitor.Opacity = 99.0;
        defaults.Sanitize();
        Assert.InRange(defaults.DesktopMonitor.Opacity, 0.25, 1.0);
    }

    [Fact]
    public void ReadOnlyPcctlService_ExposesDefenderExclusionsAndFirewallSummary_Redacted()
    {
        var scanner = new Scanner(new FakeReader(), _ => null, TimeProvider.System);
        var store = new SnapshotStore(Path.Combine(_root.FullName, "snaps"), TimeProvider.System, _ => null);
        var svc = new ReadOnlyPcctlService(
            scanner,
            store,
            [],
            "S-1-5-21-test",
            "Alice",
            defenderAdvancedReader: new FakeDefenderReader(),
            firewallReader: new FakeFirewallReader());

        var defResult = svc.GetDefenderExclusions(TestContext.Current.CancellationToken);
        Assert.True(defResult.Ok);
        Assert.NotNull(defResult.JsonPayload);
        Assert.DoesNotContain("Alice", defResult.JsonPayload!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SecretClient", defResult.JsonPayload!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Bob", defResult.JsonPayload!, StringComparison.OrdinalIgnoreCase);
        using (var doc = JsonDocument.Parse(defResult.JsonPayload!))
        {
            Assert.Equal("defender_exclusions", doc.RootElement.GetProperty("kind").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("highCount").GetInt32());
            var entries = doc.RootElement.GetProperty("entries");
            Assert.Equal(JsonValueKind.Null, entries[0].GetProperty("value").ValueKind);
            Assert.Equal(".tmp", entries[1].GetProperty("value").GetString());
        }

        // Cross-user path segment redaction
        Assert.Equal(@"C:\Users\<user>\docs", svc.RedactText(@"C:\Users\Bob\docs"));

        var fwResult = svc.GetFirewallSummary(limit: 25, cancel: TestContext.Current.CancellationToken);
        Assert.True(fwResult.Ok);
        Assert.NotNull(fwResult.JsonPayload);
        Assert.DoesNotContain("Alice", fwResult.JsonPayload!, StringComparison.OrdinalIgnoreCase);
        using (var doc = JsonDocument.Parse(fwResult.JsonPayload!))
        {
            Assert.Equal("firewall_summary", doc.RootElement.GetProperty("kind").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("highRiskCount").GetInt32());
        }

        Assert.False(svc.GetFirewallSummary(limit: 0, cancel: TestContext.Current.CancellationToken).Ok);
        Assert.False(svc.GetFirewallSummary(limit: 500, cancel: TestContext.Current.CancellationToken).Ok);
    }

    [Fact]
    public void HelperDispatcher_ThirdPartyService_ValidatesAndRefusesProtected()
    {
        var backend = new FakeServiceHelperBackend();
        var dispatcher = new HelperDispatcher(backend, TimeProvider.System);

        // Reject invalid parameters or extra fields
        var badExtra = new HelperRequest(HelperOperation.DisableThirdPartyService, ServiceName: "AcmeUpdater", ValueName: "extra");
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(badExtra).Status);
        var badName = HelperRequest.DisableThirdPartyService("bad;name");
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(badName).Status);

        // Refuse protected system service
        var prot = dispatcher.Dispatch(HelperRequest.DisableThirdPartyService("WinDefend"));
        Assert.Equal(HelperStatus.Protected, prot.Status);
        Assert.Empty(backend.Disabled);

        // Allow non-protected third-party service disable + restore
        var okDisable = dispatcher.Dispatch(HelperRequest.DisableThirdPartyService("AcmeUpdater"));
        Assert.Equal(HelperStatus.Succeeded, okDisable.Status);
        Assert.Contains("AcmeUpdater", backend.Disabled);

        var okRestore = dispatcher.Dispatch(HelperRequest.RestoreThirdPartyService("AcmeUpdater"));
        Assert.Equal(HelperStatus.Succeeded, okRestore.Status);
        Assert.Contains("AcmeUpdater", backend.Restored);
    }

    [Fact]
    public void HelperEngine_ThirdPartyService_ConsumesOneTimeApproval()
    {
        var transport = new FakeHelperTransport();
        var engine = new HelperEngine(transport, null, null, TimeProvider.System);
        var gate = new ApprovalGate();
        var req = HelperRequest.DisableThirdPartyService("AcmeUpdater");
        Assert.True(gate.ProposeHelperAction(req));
        var approval = gate.ApproveHelperAction(req);
        Assert.NotNull(approval);

        var res = engine.ExecuteThirdPartyServiceHelper(approval!, TestContext.Current.CancellationToken);
        Assert.Equal(HelperStatus.Succeeded, res.Status);
        Assert.Equal(1, transport.SentCount);
        Assert.Throws<InvalidOperationException>(() => engine.ExecuteThirdPartyServiceHelper(approval!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ServicesViewModel_PortableModeIsReadOnly_AndRoutesInstalledThroughOverlay()
    {
        var mgr = new FakeServiceManager();
        var backCalled = false;

        // Portable mode: read-only, disable/restore never call manager directly
        var portableVm = new ServicesViewModel(null, mgr, null, isInstalledBuild: false, () => backCalled = true);
        Assert.False(portableVm.CanExecuteElevated);
        Assert.True(portableVm.ShowPortableHint);

        await portableVm.EnsureLoadedAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, portableVm.TotalCount);
        Assert.Equal(1, portableVm.RunningCount);
        Assert.Equal(1, portableVm.DisabledCount);
        Assert.Equal(2, portableVm.Items.Count);

        portableVm.SearchText = "Acme";
        Assert.Single(portableVm.Items);
        Assert.Equal("AcmeUpdater", portableVm.Items[0].ServiceName);

        portableVm.DisableServiceCommand.Execute(portableVm.Items[0]);
        Assert.Empty(mgr.Disabled);

        portableVm.BackToMoreCommand.Execute(null);
        Assert.True(backCalled);

        // Installed mode with overlay: opens ApprovalGate confirmation rather than calling manager directly
        var overlay = new OverlayViewModel(null, null, Risk.Review, isTestRoot: true);
        var helperCalled = false;
        var installedVm = new ServicesViewModel(
            overlay,
            mgr,
            (_, _) => { helperCalled = true; return new(HelperStatus.Succeeded); },
            isInstalledBuild: true,
            () => { });
        Assert.True(installedVm.CanExecuteElevated);
        Assert.False(installedVm.ShowPortableHint);

        await installedVm.EnsureLoadedAsync(TestContext.Current.CancellationToken);
        installedVm.DisableServiceCommand.Execute(installedVm.Items.First(r => r.ServiceName == "AcmeUpdater"));
        Assert.True(overlay.IsOpen);
        Assert.Empty(mgr.Disabled);
        Assert.False(helperCalled);
    }

    [Fact]
    public void UserExclusions_EnforcedAtBothScanAndExecutionLayers()
    {
        var baseDir = Path.Combine(_root.FullName, "home");
        var cacheDir = Path.Combine(baseDir, "cache");
        Directory.CreateDirectory(cacheDir);
        var keepFile = Path.Combine(cacheDir, "keep.log");
        var dropFile = Path.Combine(cacheDir, "drop.tmp");
        File.WriteAllText(keepFile, "keep");
        File.WriteAllText(dropFile, "drop");

        var rule = new ScanRule("test.cache", Risk.Low, false, @"%Home%\cache");
        var exclusions = new[]
        {
            new CleanupExclusionEntry("ex-1", CleanupExclusionKind.Extension, ".log", Enabled: true, CreatedAt: DateTimeOffset.UtcNow),
        };

        var fakeReader = new TempTreeReader(cacheDir, keepFile);
        var scanner = new Scanner(fakeReader, tok => tok == "%Home%" ? baseDir : null, TimeProvider.System);

        // Scan layer excludes .log
        var scanned = scanner.Scan([rule], "u", "1", TestContext.Current.CancellationToken, userExclusions: exclusions);
        var files = scanned.Candidates.SelectMany(c => c.Files).Select(f => f.Path).ToList();
        Assert.Contains(dropFile, files);
        Assert.DoesNotContain(keepFile, files);

        // Execution layer independently excludes .log even if present in an older snapshot
        var unscopedSnap = scanner.Scan([rule], "u", "1", TestContext.Current.CancellationToken);
        var plan = ScanPlans.Plan(unscopedSnap, new HashSet<string> { rule.Id });
        var gate = new ApprovalGate();
        Assert.True(gate.Propose(plan, unscopedSnap));
        var approval = gate.Approve(plan, unscopedSnap);
        Assert.NotNull(approval);

        var cleaner = new RecordingCleaner();
        var restorer = new FileCleaner();
        var scope = FileCleaner.CreateScope(baseDir);
        var journal = restorer.CreateOperationJournal(Path.Combine(baseDir, "_journal"), scope);
        var quarantine = restorer.CreateQuarantineStore(Path.Combine(baseDir, "_quar"), TimeProvider.System, scope);
        var engine = new CleanupEngine(cleaner, tok => tok == "%Home%" ? baseDir : null, journal, quarantine, scope, TimeProvider.System);

        var summary = engine.Execute(approval!, [rule], TestContext.Current.CancellationToken, userExclusions: exclusions);
        Assert.DoesNotContain(keepFile, cleaner.Touched);
        Assert.Contains(dropFile, cleaner.Touched);
        Assert.Contains(summary.Files, r => r.Path == keepFile && r.Outcome == CleanOutcome.Skipped);
    }

    [Fact]
    public void ServiceBackupStore_CorruptFile_RefusesOverwrite()
    {
        var path = Path.Combine(_root.FullName, "service-backups.json");
        const string corrupt = "{ not valid json";
        File.WriteAllText(path, corrupt);
        var store = new ServiceBackupStore(path);

        Assert.Throws<JsonException>(() => store.SaveOriginalIfAbsent(
            new ServiceBackupEntry("AcmeUpdater", "Acme Updater", ServiceStartMode.Auto, @"C:\Program Files\Acme\u.exe", DateTimeOffset.UtcNow)));
        Assert.Equal(corrupt, File.ReadAllText(path));
    }

    [Fact]
    public void ThirdPartyServicePolicy_ProtectsSystem32CatalogSignedBuiltIns()
    {
        Assert.True(ThirdPartyServicePolicy.IsProtectedService("ALG", @"C:\Windows\System32\alg.exe", isMicrosoftSigned: false, out _, @"C:\Windows"));
        Assert.True(ThirdPartyServicePolicy.IsProtectedService("wbengine", "\"C:\\Windows\\system32\\wbengine.exe\"", isMicrosoftSigned: false, out _, @"C:\Windows"));
        Assert.False(ThirdPartyServicePolicy.IsProtectedService("AcmeUpdater", @"C:\Program Files\Acme\updater.exe", isMicrosoftSigned: false, out _, @"C:\Windows"));
    }

    private sealed class TempTreeReader(string cacheDir, string keepFile) : IFileReader
    {
        public RootState Probe(string path) =>
            string.Equals(path, cacheDir, StringComparison.OrdinalIgnoreCase) ? RootState.Directory : RootState.Missing;

        public IReadOnlyList<DirectoryEntry> List(string directory) =>
            string.Equals(directory, cacheDir, StringComparison.OrdinalIgnoreCase)
                ? [new("keep.log", EntryKind.File, DateTime.UtcNow), new("drop.tmp", EntryKind.File, DateTime.UtcNow)]
                : [];

        public FileFacts Identify(string path) =>
            new(new FileIdentity(1, 0, (ulong)(string.Equals(path, keepFile, StringComparison.OrdinalIgnoreCase) ? 1 : 2)), 4, DateTime.UtcNow, 1);
    }

    private sealed class RecordingCleaner : IFileCleaner
    {
        public List<string> Touched { get; } = [];
        public long? AvailableFreeBytes(string path) => 1_000_000;

        public CleanFileOutcome DeleteVerified(string path, FileFacts expected, DateTime? maxModifiedUtc)
        {
            Touched.Add(path);
            return new(CleanOutcome.Deleted, CleanReason.None, expected.Links, expected.Bytes);
        }

        public QuarantineFileOutcome QuarantineVerified(
            string path, FileFacts expected, DateTime? maxModifiedUtc,
            string destinationPayloadPath, Action<string, string> onPayloadReady)
        {
            Touched.Add(path);
            return new(CleanOutcome.Quarantined, CleanReason.None, "abc", expected.Links, expected.Bytes);
        }
    }

    private sealed class FakeReader : IFileReader
    {
        public RootState Probe(string path) => RootState.Missing;
        public IReadOnlyList<DirectoryEntry> List(string directory) => [];
        public FileFacts Identify(string path) => throw new FileNotFoundException(path);
    }

    private sealed class FakeDefenderReader : IDefenderAdvancedReader
    {
        public Task<DefenderExclusionAudit> ReadExclusionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DefenderExclusionAudit(
                IsAvailable: true,
                AccessDenied: false,
                [
                    new DefenderExclusionEntry(DefenderExclusionKind.Path, @"D:\SecretClient\ProjectX\Users\Bob", DefenderExclusionRisk.High, ["user_downloads"]),
                    new DefenderExclusionEntry(DefenderExclusionKind.Extension, ".tmp", DefenderExclusionRisk.Low, ["specific"]),
                ],
                DateTimeOffset.UtcNow,
                UnavailableReason: null));

        public Task<IReadOnlyList<AsrRuleStatus>> ReadAsrRulesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AsrRuleStatus>>([]);

        public Task<CfaStatus> ReadCfaStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new CfaStatus(false, false, CfaMode.Unknown, [], [], DateTimeOffset.UtcNow));

        public Task<ExtendedSecurityBaseline> ReadExtendedBaselineAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DefenderAdvancedSnapshot> ReadAllAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeFirewallReader : IFirewallReadOnlyReader
    {
        public Task<FirewallAuditSnapshot> AuditAsync(int maxRules = FirewallPolicy.DefaultMaxRules, CancellationToken cancellationToken = default) =>
            Task.FromResult(new FirewallAuditSnapshot(
                DateTimeOffset.UtcNow,
                Readable: true,
                HasElevatedAccess: false,
                [new FirewallProfileStatus(FirewallProfileKind.Public, true, FirewallAction.Block, FirewallAction.Allow, false, false)],
                [new FirewallRuleEntry("Allow Alice Debug", "desc", "group", @"C:\Users\Alice\app.exe", null, "TCP", "Any", "Any", "Any", "Any", FirewallDirection.Inbound, FirewallAction.Allow, true, [FirewallProfileKind.Public], false, FirewallRiskLevel.High, "public_any_inbound")],
                1,
                false));
    }

    private sealed class FakeServiceManager : IThirdPartyServiceManager
    {
        public List<string> Disabled { get; } = [];
        public List<string> Restored { get; } = [];

        public IReadOnlyList<ThirdPartyServiceInfo> ListThirdPartyServices(bool checkSignatures = true, CancellationToken cancel = default) =>
        [
            new("AcmeUpdater", "Acme Updater", @"C:\Program Files\Acme\upd.exe", "LocalSystem", ServiceStartMode.Auto, ServiceRunState.Running, 0x10, false),
            new("OldVendor", "Old Vendor Helper", @"C:\Program Files\Vendor\h.exe", "LocalSystem", ServiceStartMode.Disabled, ServiceRunState.Stopped, 0x10, false),
        ];

        public ServiceActionResult DisableService(string serviceName, CancellationToken cancel = default)
        {
            Disabled.Add(serviceName);
            return new ServiceActionResult(true, serviceName, ServiceStartMode.Auto, ServiceStartMode.Disabled, "ok");
        }

        public ServiceActionResult RestoreService(string serviceName, CancellationToken cancel = default)
        {
            Restored.Add(serviceName);
            return new ServiceActionResult(true, serviceName, ServiceStartMode.Disabled, ServiceStartMode.Auto, "ok");
        }
    }

    private sealed class FakeHelperTransport : IHelperTransport
    {
        public bool IsAvailable => true;
        public int SentCount { get; private set; }
        public HelperResponse Send(HelperRequest request, CancellationToken cancel = default)
        {
            SentCount++;
            return new(HelperStatus.Succeeded);
        }
    }

    private sealed class FakeServiceHelperBackend : IHelperBackend
    {
        public List<string> Disabled { get; } = [];
        public List<string> Restored { get; } = [];

        public ServiceActionResult DisableThirdPartyService(string serviceName, CancellationToken cancel = default)
        {
            Disabled.Add(serviceName);
            return new(true, serviceName, ServiceStartMode.Auto, ServiceStartMode.Disabled);
        }

        public ServiceActionResult RestoreThirdPartyService(string serviceName, CancellationToken cancel = default)
        {
            Restored.Add(serviceName);
            return new(true, serviceName, ServiceStartMode.Disabled, ServiceStartMode.Auto);
        }

        public bool TryFindMachineStartup(StartupSourceKind source, string? valueName, string? taskPath, out StartupEntry? entry) { entry = null; return false; }
        public bool TryReadMachineApprovedBytes(StartupSourceKind source, string valueName, out byte[]? bytes) { bytes = null; return false; }
        public void WriteMachineApprovedBytes(StartupSourceKind source, string valueName, byte[]? bytes) { }
        public bool TryReadMachineTaskEnabled(string taskPath, out bool enabled) { enabled = false; return false; }
        public void WriteMachineTaskEnabled(string taskPath, bool enabled) { }
        public DefenderPuaState ReadDefenderPuaState() => new(false, false, null, null);
        public bool TrySetDefenderPua(ProtectionMode target, out int errorCode) { errorCode = 0; return false; }
        public bool SaveOriginalPuaBackupIfAbsent(ProtectionMode originalMode, DateTimeOffset recordedAt) => false;
        public DefenderPuaBackupRecord? LoadTrustedPuaBackup() => null;
        public void DeleteTrustedPuaBackup() { }
        public bool SaveTrustedStartupBackupIfAbsent(StartupBackupRecord record) => false;
        public StartupBackupRecord? LoadTrustedStartupBackup(string entryId) => null;
        public void DeleteTrustedStartupBackup(string entryId) { }
        public bool TryFindMachineLeftover(LeftoverKind kind, string? registrySubKey, string? valueName, string? taskPath, string? serviceName, out LeftoverItem? item) { item = null; return false; }
        public TargetCheckOutcome VerifyMachineLeftoverTargetMissing(LeftoverItem item) => TargetCheckOutcome.ConfirmedMissing;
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
}
