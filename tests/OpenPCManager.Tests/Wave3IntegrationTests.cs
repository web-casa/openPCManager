using System.Diagnostics;
using OpenPCManager.App;
using OpenPCManager.App.Controls;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Diagnostics;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Repair;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.SystemClean;
using OpenPCManager.Core.Tools;
using OpenPCManager.Windows;
using System.Net;
using System.Net.Http;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave3IntegrationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("opcm-w3-int-");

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

    [Theory]
    [InlineData(RepairActionId.DismCheckHealth)]
    [InlineData(RepairActionId.DismRestoreHealth)]
    [InlineData(RepairActionId.SfcScanNow)]
    [InlineData(RepairActionId.RebuildIconCache)]
    [InlineData(RepairActionId.RebuildFontCache)]
    [InlineData(RepairActionId.ResetPrintSpooler)]
    [InlineData(RepairActionId.ResetWinsockIp)]
    public void HelperRequest_RunRepairAction_AcceptsAllAllowListedIds(RepairActionId actionId)
    {
        var req = HelperRequest.RunRepairAction(actionId);
        Assert.True(req.Validate(out var reason), reason);
    }

    [Fact]
    public void HelperRequest_RunRepairAction_RejectsInvalidAndExtraParameters()
    {
        Assert.False(new HelperRequest(HelperOperation.RunRepairAction, RepairAction: (RepairActionId)999).Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.RunRepairAction, RepairAction: null).Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.RunRepairAction, RepairAction: RepairActionId.DismCheckHealth, ServiceName: "Spooler").Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.RunRepairAction, RepairAction: RepairActionId.DismCheckHealth, SystemCacheTarget: SystemCacheTargetId.WindowsUpdateDownload).Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.CleanSystemCache, SystemCacheTarget: SystemCacheTargetId.WindowsUpdateDownload, RepairAction: RepairActionId.DismCheckHealth).Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.DisableThirdPartyService, ServiceName: "AcmeSvc", RepairAction: RepairActionId.ResetPrintSpooler).Validate(out _));
        Assert.False(new HelperRequest(HelperOperation.ReadStorageReliability, RepairAction: RepairActionId.DismCheckHealth).Validate(out _));
    }

    [Fact]
    public void HelperDispatcher_RunRepairAction_MapsStatusAndBoundsLongCjkOutputTail()
    {
        var longCjk = new string('中', 4000);
        var backend = new FakeRepairBackend
        {
            NextResult = new RepairExecutionResult(
                RepairActionId.SfcScanNow,
                RepairExecutionStatus.RebootRequired,
                3010,
                "Pending reboot",
                longCjk,
                RebootAdvised: true),
        };
        var dispatcher = new HelperDispatcher(backend, TimeProvider.System);
        var response = dispatcher.Dispatch(HelperRequest.RunRepairAction(RepairActionId.SfcScanNow));

        Assert.Equal(HelperStatus.Succeeded, response.Status);
        Assert.NotNull(response.RepairResult);
        Assert.True(response.RepairResult!.RebootAdvised);
        Assert.True(response.RepairResult.OutputTail.Length <= 1500);

        var serialized = HelperPipeProtocol.SerializeResponse(response);
        Assert.True(serialized.Length <= HelperPipeProtocol.MaxMessageBytes,
            $"Serialized response ({serialized.Length} bytes) exceeded IPC limit {HelperPipeProtocol.MaxMessageBytes}.");
    }

    [Fact]
    public void HelperDispatcher_RunRepairAction_MapsRejectedCancelledAndFailed()
    {
        var backend = new FakeRepairBackend();
        var dispatcher = new HelperDispatcher(backend, TimeProvider.System);

        backend.NextResult = new RepairExecutionResult(RepairActionId.ResetWinsockIp, RepairExecutionStatus.Rejected, -1, "Rejected", "");
        Assert.Equal(HelperStatus.Rejected, dispatcher.Dispatch(HelperRequest.RunRepairAction(RepairActionId.ResetWinsockIp)).Status);

        backend.NextResult = new RepairExecutionResult(RepairActionId.ResetWinsockIp, RepairExecutionStatus.Cancelled, -1, "Cancelled", "");
        Assert.Equal(HelperStatus.Cancelled, dispatcher.Dispatch(HelperRequest.RunRepairAction(RepairActionId.ResetWinsockIp)).Status);

        backend.NextResult = new RepairExecutionResult(RepairActionId.ResetWinsockIp, RepairExecutionStatus.Failed, 1, "Failed", "");
        Assert.Equal(HelperStatus.Failed, dispatcher.Dispatch(HelperRequest.RunRepairAction(RepairActionId.ResetWinsockIp)).Status);
    }

    [Fact]
    public void HelperEngine_ExecuteRepairActionHelper_EnforcesOneTimeApprovalAndAvailability()
    {
        var clock = TimeProvider.System;
        var gate = new ApprovalGate(clock);
        var req = HelperRequest.RunRepairAction(RepairActionId.DismCheckHealth);
        Assert.True(gate.ProposeHelperAction(req));
        var approval = gate.ApproveHelperAction(req)!;

        var transport = new RecordingTransport { IsAvailable = true };
        var engine = new HelperEngine(transport, null, null, clock);

        var first = engine.ExecuteRepairActionHelper(approval, TestContext.Current.CancellationToken);
        Assert.Equal(HelperStatus.Succeeded, first.Status);
        Assert.Equal(1, transport.Calls);

        Assert.Throws<InvalidOperationException>(() =>
            engine.ExecuteRepairActionHelper(approval, TestContext.Current.CancellationToken));

        var wrongReq = HelperRequest.CleanSystemCache(SystemCacheTargetId.WindowsUpdateDownload);
        Assert.True(gate.ProposeHelperAction(wrongReq));
        var wrongApproval = gate.ApproveHelperAction(wrongReq)!;
        Assert.Equal(HelperStatus.Rejected, engine.ExecuteRepairActionHelper(wrongApproval, TestContext.Current.CancellationToken).Status);

        transport.IsAvailable = false;
        Assert.True(gate.ProposeHelperAction(req));
        var unavailApproval = gate.ApproveHelperAction(req)!;
        Assert.Equal(HelperStatus.NotInstalled, engine.ExecuteRepairActionHelper(unavailApproval, TestContext.Current.CancellationToken).Status);
    }

    [Fact]
    public void AppSettings_Wave3Defaults_AreOfflineAndDefenderOnly_AndRoundTrip()
    {
        var defaults = new AppSettings();
        Assert.False(defaults.MultiEngineScanEnabled);
        Assert.False(defaults.AllowOnlineUpdateCheck);

        var settingsPath = Path.Combine(_root.FullName, "settings.json");
        var store = new SettingsStore(settingsPath);
        Assert.True(store.Save(new AppSettings
        {
            MultiEngineScanEnabled = true,
            AllowOnlineUpdateCheck = true,
        }));

        var loaded = store.Load();
        Assert.True(loaded.MultiEngineScanEnabled);
        Assert.True(loaded.AllowOnlineUpdateCheck);
    }

    [Fact]
    public async Task ToolboxViewModel_PortableGuard_RegPreview_OfflineHash_AndNoSilentWingetFlags()
    {
        var calls = 0;
        var vm = new ToolboxViewModel(
            overlay: null,
            executeRepairAction: (_, _) => { calls++; return new(HelperStatus.Succeeded); },
            isInstalledBuild: false,
            peAnalyzer: new PeDependencyAnalyzer(),
            peSignatureInspector: null,
            fileLockFinder: null,
            fileHashVerifier: null,
            hashReputationClient: new FakeHashReputationClient(),
            envPathManager: null,
            pickFile: null,
            backToMore: () => { });

        Assert.False(vm.CanExecuteElevated);
        Assert.True(vm.ShowPortableHint);
        Assert.Equal(7, vm.RepairActions.Count);

        vm.RunRepairActionCommand.Execute(vm.RepairActions[0]);
        Assert.Equal(0, calls);

        var depRow = new PeDependencyRow(
            "vcruntime140.dll", "Import", "Missing", Tone.Danger, "", "", "Microsoft.VCRedist.2015+.x64", true);
        Assert.Equal("winget install --id Microsoft.VCRedist.2015+.x64 -e", depRow.WingetInstallCommand);
        Assert.DoesNotContain("--accept-package-agreements", depRow.WingetInstallCommand!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--accept-source-agreements", depRow.WingetInstallCommand!, StringComparison.OrdinalIgnoreCase);

        var regPath = Path.Combine(_root.FullName, "sample.reg");
        File.WriteAllText(regPath, "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\Software\\Microsoft\\Windows\\CurrentVersion\\Run]\r\n\"Test\"=\"calc.exe\"\r\n");
        vm.RegFilePath = regPath;
        vm.PreviewRegFile();
        Assert.True(vm.HasRegReport);
        Assert.Single(vm.RegRows);
        Assert.Equal(Loc.Get("Toolbox_RegRisk_High"), vm.RegRiskText);

        vm.Sha256Text = new string('a', 64);
        Assert.False(vm.AllowHashLookupOnline);
        await vm.LookupHashReputationAsync();
        Assert.True(vm.HasReputationText);
        Assert.False(string.IsNullOrWhiteSpace(vm.ReputationText));
    }

    [Fact]
    public async Task ToolboxViewModel_AnalyzePeAsync_RejectsReparsePointJunction()
    {
        var realDir = Directory.CreateDirectory(Path.Combine(_root.FullName, "real-pe"));
        var linkDir = Path.Combine(_root.FullName, "link-pe");
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkDir}\" \"{realDir.FullName}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        using (var p = Process.Start(psi)!)
        {
            p.WaitForExit(5000);
            Assert.Equal(0, p.ExitCode);
        }

        var pePath = Path.Combine(linkDir, "dummy.exe");
        File.WriteAllBytes(pePath, [0x4D, 0x5A, 0x00, 0x00]);

        var vm = new ToolboxViewModel(
            overlay: null,
            executeRepairAction: null,
            isInstalledBuild: false,
            peAnalyzer: new PeDependencyAnalyzer(),
            peSignatureInspector: null,
            fileLockFinder: null,
            fileHashVerifier: null,
            hashReputationClient: null,
            envPathManager: null,
            pickFile: null,
            backToMore: () => { });

        vm.PeFilePath = pePath;
        await vm.AnalyzePeAsync();
        Assert.False(vm.HasPeReport);
        Assert.True(vm.HasStatus);
    }

    [Fact]
    public void CockpitViewModel_MultiEngineDefaultsOff_AndTogglePersists()
    {
        var settings = new AppSettings();
        var saves = 0;
        var cockpit = new CockpitViewModel(
            new FakeSecurityReader(),
            new FakeSystemMeter(),
            engineSetupManager: new EngineSetupManager(Path.Combine(_root.FullName, "engines")),
            settings: settings,
            saveSettingsNow: () => saves++);

        Assert.True(cockpit.ShowMultiEngineSection);
        Assert.False(cockpit.MultiEngineScanEnabled);
        Assert.False(cockpit.CanRunMultiEngineScan);

        cockpit.MultiEngineScanEnabled = true;
        Assert.True(settings.MultiEngineScanEnabled);
        Assert.Equal(1, saves);
    }

    [Fact]
    public void MainViewModel_ToolboxNavigation_HighlightsMore_AndKeeps10ClassicTabs()
    {
        var settings = new AppSettings();
        var scanSession = new ScanSession((_, _) => throw new NotSupportedException());
        var main = new MainViewModel(
            HealthSnapshot.Sample,
            settings,
            () => { },
            Page.Home,
            new FakeSecurityReader(),
            new FakeSystemMeter(),
            scanSession);

        Assert.Equal(10, main.ClassicTabs.Count);
        Assert.False(main.AllowOnlineUpdateCheck);
        Assert.False(main.CanCheckAppUpdates);

        main.NavigateCommand.Execute(Page.Toolbox);
        Assert.True(main.IsToolbox);
        Assert.True(main.ShowsThisPc);
        Assert.True(main.MoreItem.IsSelected);
    }

    [Fact]
    public async Task MultiEngineOrchestrator_DefenderOnlyWithoutDefender_ReturnsExplicitUnavailable()
    {
        var orchestrator = new MultiEngineScanOrchestrator([new PeHeuristicEngineAdapter()]);
        var report = await orchestrator.ScanAsync(_root.FullName, MultiEngineScanMode.DefenderOnly, cancel: TestContext.Current.CancellationToken);
        var single = Assert.Single(report.EngineReports);
        Assert.Equal(ScanEngineKind.Defender, single.Engine);
        Assert.Equal(EngineRunStatus.Unavailable, single.Status);
    }

    [Fact]
    public async Task LocalFilePathGuard_RejectsUncDeviceAndJunction_AcrossTools()
    {
        Assert.False(LocalFilePathGuard.TryValidateLocalRegularFile(@"\\attacker\share\evil.reg", out _, out _));
        Assert.False(LocalFilePathGuard.TryValidateLocalRegularFile(@"\\.\C:\Windows\System32\cmd.exe", out _, out _));
        Assert.False(RegFileParser.ParseFile(@"\\attacker\share\evil.reg").Succeeded);
        Assert.False(new PeDependencyAnalyzer().Analyze(@"\\attacker\share\evil.dll").IsValidPe);
        Assert.False(new PeSignatureInspector().Inspect(@"\\attacker\share\evil.exe", TestContext.Current.CancellationToken).Exists);
        await Assert.ThrowsAsync<IOException>(() =>
            new FileHashVerifier().ComputeAllAsync(@"\\attacker\share\evil.bin", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void RegFileParser_FlagsHighRiskPersistenceValueNames()
    {
        var path = Path.Combine(_root.FullName, "persist.reg");
        File.WriteAllText(path,
            "Windows Registry Editor Version 5.00\r\n\r\n" +
            "[HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Windows]\r\n" +
            "\"AppInit_DLLs\"=\"evil.dll\"\r\n");

        var parsed = RegFileParser.ParseFile(path);
        Assert.True(parsed.Succeeded);
        var doc = parsed.Document!;
        Assert.Equal(RegRiskLevel.High, doc.HighestRisk);
        Assert.Equal(RegRiskLevel.High, doc.Keys[0].Values[0].RiskLevel);
    }

    [Fact]
    public void HostsEditorManager_BlocksInjection_ForgedWarnings_AndCriticalRestore()
    {
        var hostsPath = Path.Combine(_root.FullName, "hosts");
        var backupDir = Path.Combine(_root.FullName, "hosts-backups");
        File.WriteAllText(hostsPath, "127.0.0.1 localhost\r\n");
        var mgr = new HostsEditorManager(hostsPath, backupDir);
        var doc = HostsEditorManager.Parse(File.ReadAllText(hostsPath));

        Assert.Throws<ArgumentException>(() =>
            HostsEditorManager.AddEntry(doc, "1.2.3.4", ["example.com"], inlineComment: "ok\n0.0.0.0 windowsupdate.com"));

        // Forge Warnings = null on a critical domain entry: Save must still re-parse and block.
        var forged = doc with
        {
            Lines =
            [
                new HostsLineItem(1, HostsLineKind.Entry, "0.0.0.0 windowsupdate.com", true, "0.0.0.0", ["windowsupdate.com"], null, Warnings: null),
            ],
        };
        var saveRes = mgr.Save(forged, createBackupFirst: false, allowCriticalDomains: false);
        Assert.False(saveRes.Succeeded);
        Assert.NotEmpty(saveRes.Warnings);

        // Snapshot containing critical domain must be blocked on restore unless allowCriticalDomains=true.
        File.WriteAllText(hostsPath, "0.0.0.0 windowsupdate.com\r\n");
        var snap = mgr.CreateSnapshot();
        Assert.True(snap.Succeeded);
        File.WriteAllText(hostsPath, "127.0.0.1 localhost\r\n");
        Assert.False(mgr.RestoreSnapshot(snap.Snapshot!.SnapshotId, createBackupBeforeRestore: false, allowCriticalDomains: false).Succeeded);
        Assert.True(mgr.RestoreSnapshot(snap.Snapshot!.SnapshotId, createBackupBeforeRestore: false, allowCriticalDomains: true).Succeeded);
    }

    [Fact]
    public async Task HashReputationClient_Unconfigured_RejectsRedirects_AndBoundsSize()
    {
        var unconfigured = new HashReputationClient();
        Assert.False(unconfigured.IsConfigured);

        using var redirectHandler = new StubHttpHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.Found)
            {
                Headers = { Location = new Uri("https://evil.example/steal") },
            });
        using var redirectClient = new HashReputationClient(
            new Uri("https://api.example/files"), "secret-key", httpHandler: redirectHandler);
        Assert.True(redirectClient.IsConfigured);
        var redirRes = await redirectClient.LookupSha256Async(new string('a', 64), allowOnlineLookup: true, TestContext.Current.CancellationToken);
        Assert.Equal(HashReputationStatus.Error, redirRes.Status);
        Assert.Contains("Redirect", redirRes.Detail ?? "", StringComparison.OrdinalIgnoreCase);

        using var hugeHandler = new StubHttpHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(new string('x', HashReputationClient.MaxResponseBytes + 1024)),
            });
        using var hugeClient = new HashReputationClient(
            new Uri("https://api.example/files"), httpHandler: hugeHandler);
        var hugeRes = await hugeClient.LookupSha256Async(new string('a', 64), allowOnlineLookup: true, TestContext.Current.CancellationToken);
        Assert.Equal(HashReputationStatus.Error, hugeRes.Status);
        Assert.Contains("exceeded", hugeRes.Detail ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HelperDispatcher_ForwardsCancellationToken_ToRunRepairAction()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var backend = new FakeRepairBackend
        {
            RespectCancellation = true,
        };
        var dispatcher = new HelperDispatcher(backend, TimeProvider.System);
        var resp = dispatcher.DispatchCancellable(HelperRequest.RunRepairAction(RepairActionId.DismCheckHealth), cts.Token);
        Assert.Equal(HelperStatus.Cancelled, resp.Status);
    }

    [Fact]
    public async Task WindowsRepairExecutor_HandlePinnedDeletion_RemovesRealFile_AndSkipsJunction()
    {
        var explorerDir = Directory.CreateDirectory(Path.Combine(_root.FullName, "explorer-cache"));
        var targetIcon = Path.Combine(explorerDir.FullName, "iconcache_32.db");
        var keepFile = Path.Combine(explorerDir.FullName, "keep.txt");
        File.WriteAllText(targetIcon, "cache");
        File.WriteAllText(keepFile, "keep");

        var realOutside = Directory.CreateDirectory(Path.Combine(_root.FullName, "outside-cache"));
        var outsideIcon = Path.Combine(realOutside.FullName, "iconcache_96.db");
        File.WriteAllText(outsideIcon, "must-survive");
        var junctionDir = Path.Combine(_root.FullName, "junction-cache");
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionDir}\" \"{realOutside.FullName}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        using (var p = Process.Start(psi)!)
        {
            p.WaitForExit(5000);
            Assert.Equal(0, p.ExitCode);
        }

        var execReal = new WindowsRepairExecutor(paths: new RepairExecutorPaths(
            Environment.SystemDirectory, explorerDir.FullName, "", ""));
        var okRes = await execReal.ExecuteAsync(RepairActionId.RebuildIconCache, TestContext.Current.CancellationToken);
        Assert.Equal(RepairExecutionStatus.Succeeded, okRes.Status);
        Assert.False(File.Exists(targetIcon));
        Assert.True(File.Exists(keepFile));

        var execJunction = new WindowsRepairExecutor(paths: new RepairExecutorPaths(
            Environment.SystemDirectory, junctionDir, "", ""));
        var rejRes = await execJunction.ExecuteAsync(RepairActionId.RebuildIconCache, TestContext.Current.CancellationToken);
        Assert.Equal(RepairExecutionStatus.Rejected, rejRes.Status);
        Assert.True(File.Exists(outsideIcon));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class FakeRepairBackend : IHelperBackend
    {
        public bool RespectCancellation { get; set; }
        public RepairExecutionResult NextResult { get; set; } =
            new(RepairActionId.DismCheckHealth, RepairExecutionStatus.Succeeded, 0, "OK", "Healthy");

        public RepairExecutionResult RunRepairAction(RepairActionId actionId, CancellationToken cancel = default) =>
            RespectCancellation && cancel.IsCancellationRequested
                ? new(actionId, RepairExecutionStatus.Cancelled, -1, "Cancelled", "")
                : NextResult;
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

    private sealed class RecordingTransport : IHelperTransport
    {
        public bool IsAvailable { get; set; }
        public int Calls { get; private set; }
        public HelperResponse Send(HelperRequest request, CancellationToken cancel = default)
        {
            Calls++;
            return new(HelperStatus.Succeeded);
        }
    }

    private sealed class FakeHashReputationClient : IHashReputationClient
    {
        public Task<HashReputationResult> LookupSha256Async(string sha256Hex, bool allowOnlineLookup = false, CancellationToken cancel = default) =>
            Task.FromResult(allowOnlineLookup
                ? new HashReputationResult(HashReputationStatus.NotFound, sha256Hex, "Test")
                : new HashReputationResult(HashReputationStatus.OfflineRefused, sha256Hex));
    }

    private sealed class FakeSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class FakeSystemMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(0, 0, 1, 0, 1, 0, 0);
    }
}
