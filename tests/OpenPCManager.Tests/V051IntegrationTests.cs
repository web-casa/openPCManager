using System.Reflection;
using OpenPCManager.App;
using OpenPCManager.App.Controls;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Diagnostics;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Popups;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.SystemClean;
using OpenPCManager.Core.Tools;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class V051IntegrationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("opcm-v051-int-");

    public void Dispose()
    {
        try
        {
            _root.Delete(recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class StubSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class StubSystemMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(0, 1, 2, 1, 2, 0, 0);
    }

    private sealed class FakeWinGetService : IWinGetService
    {
        public int InstallCalls { get; private set; }
        public int UpgradeCalls { get; private set; }
        public string? LastPackageId { get; private set; }

        public WinGetAvailability GetAvailability() =>
            new(WinGetAvailabilityStatus.Available, @"C:\Windows\System32\winget.exe");

        public Task<WinGetCheckResult> CheckUpgradesAsync(CancellationToken cancel = default) =>
            Task.FromResult(new WinGetCheckResult(true, [], 0, ""));

        public Task<WinGetUpgradeResult> UpgradePackageAsync(string packageId, CancellationToken cancel = default) =>
            UpgradePackageAsync(packageId, acceptPackageAgreements: false, acceptSourceAgreements: false, cancel);

        public Task<WinGetUpgradeResult> UpgradePackageAsync(string packageId, bool acceptPackageAgreements, bool acceptSourceAgreements, CancellationToken cancel = default)
        {
            Assert.False(acceptPackageAgreements);
            Assert.False(acceptSourceAgreements);
            UpgradeCalls++;
            LastPackageId = packageId;
            return Task.FromResult(new WinGetUpgradeResult(true, packageId, 0, "ok", ""));
        }

        public Task<WinGetUpgradeResult> InstallPackageAsync(string packageId, bool acceptPackageAgreements, bool acceptSourceAgreements, CancellationToken cancel = default)
        {
            Assert.False(acceptPackageAgreements);
            Assert.False(acceptSourceAgreements);
            InstallCalls++;
            LastPackageId = packageId;
            return Task.FromResult(new WinGetUpgradeResult(true, packageId, 0, "ok", ""));
        }
    }

    private sealed class FakeProcessReader(IReadOnlyList<ProcessInstance> items) : IProcessReader
    {
        public IReadOnlyList<ProcessInstance> ListCurrentUserProcesses() => items;
    }

    private sealed class FakeProcessDetailInspector(ProcessDetailInfo? info) : IProcessDetailInspector
    {
        public int Calls { get; private set; }
        public int LastPid { get; private set; }

        public ProcessDetailInfo? Inspect(int pid, CancellationToken cancel = default)
        {
            Calls++;
            LastPid = pid;
            return info;
        }
    }

    private sealed class FakeEnvPathManager : IEnvPathManager
    {
        public string UserPath { get; set; } = @"C:\Existing;C:\Existing;C:\Missing";
        public string MachinePath { get; set; } = @"C:\Windows\System32;C:\Windows\System32";

        public EnvPathDiagnostics Analyze(EnvPathScope scope) =>
            EnvPathManager.AnalyzeRaw(
                scope,
                scope == EnvPathScope.User ? UserPath : MachinePath,
                s => s,
                p => p.Contains("Existing", StringComparison.OrdinalIgnoreCase) || p.Contains("System32", StringComparison.OrdinalIgnoreCase));

        public EnvPathBackupResult CreateBackup(EnvPathScope scope, string backupPath, string? note = null)
        {
            var mgr = new EnvPathManager(
                s => s == EnvPathScope.User ? UserPath : MachinePath,
                (s, v) => { if (s == EnvPathScope.User) UserPath = v; else MachinePath = v; });
            return mgr.CreateBackup(scope, backupPath, note);
        }

        public bool TryLoadBackups(string backupPath, out IReadOnlyList<EnvPathBackupRecord> records, out string? error)
        {
            var mgr = new EnvPathManager(
                s => s == EnvPathScope.User ? UserPath : MachinePath,
                (s, v) => { if (s == EnvPathScope.User) UserPath = v; else MachinePath = v; });
            return mgr.TryLoadBackups(backupPath, out records, out error);
        }

        public EnvPathRollbackResult Rollback(string backupPath, string backupId)
        {
            var mgr = new EnvPathManager(
                s => s == EnvPathScope.User ? UserPath : MachinePath,
                (s, v) => { if (s == EnvPathScope.User) UserPath = v; else MachinePath = v; });
            return mgr.Rollback(backupPath, backupId);
        }
    }

    private sealed class FakeHashConfigStore : IHashReputationConfigStore
    {
        public HashReputationCredentials Stored { get; set; } = HashReputationCredentials.Disabled;
        public string? LastSavedKey { get; private set; }
        public string? LastSavedUrl { get; private set; }
        public bool LastSavedEnabled { get; private set; }

        public HashReputationConfig Load() =>
            new(Stored.Enabled, Stored.EndpointBaseUri?.AbsoluteUri, Stored.ProviderName, !string.IsNullOrEmpty(Stored.ApiKey));

        public HashReputationCredentials LoadCredentials() => Stored;

        public void Save(bool enabled, string? endpointBaseUrl, string? providerName, string? apiKey)
        {
            LastSavedEnabled = enabled;
            LastSavedUrl = endpointBaseUrl;
            LastSavedKey = apiKey;
            Uri? uri = endpointBaseUrl is null ? null : new Uri(endpointBaseUrl);
            Stored = new HashReputationCredentials(enabled, uri, providerName, apiKey);
        }

        public void Clear()
        {
            Stored = HashReputationCredentials.Disabled;
            LastSavedKey = null;
            LastSavedUrl = null;
            LastSavedEnabled = false;
        }
    }

    [Fact]
    public async Task CockpitViewModel_DispatchDefenderPolicy_SetsLastBackupId_EvenWhenTargetIsNull()
    {
        var overlay = new OverlayViewModel();
        HelperRequest? captured = null;
        var cockpit = new CockpitViewModel(
            new StubSecurityReader(),
            new StubSystemMeter(),
            overlay,
            isInstalledBuild: true,
            executeDefenderPolicy: (approved, _) =>
            {
                captured = approved.Request;
                return new HelperResponse(HelperStatus.Succeeded, BackupId: "def-bak-cfa-01");
            });

        var dispatch = typeof(CockpitViewModel).GetMethod("DispatchDefenderUiPolicy", BindingFlags.NonPublic | BindingFlags.Instance)!;

        // CFA mode change has Target == null; LastBackupId must still be recorded!
        var cfaCmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindSetCfaMode,
            Target: null,
            ModeValue: 2,
            ExclusionKind: null,
            BackupId: null,
            Summary: "Set CFA Audit",
            Detail: "Audit");
        dispatch.Invoke(cockpit, [cfaCmd, () => { }]);

        Assert.True(overlay.IsOpen);
        overlay.ConfirmCommand.Execute(null);
        await WaitUntilNotRunningAsync(overlay);

        Assert.NotNull(captured);
        Assert.Equal(HelperOperation.ApplyDefenderPolicy, captured!.Operation);
        Assert.Equal(DefenderPolicyActionKind.SetCfaMode, captured.DefenderAction);
        Assert.Equal("def-bak-cfa-01", cockpit.DefenderAdvanced.LastBackupId);

        // ASR rule change has Target GUID; both per-target backup and LastBackupId should update.
        const string asrGuid = "be9ba2d9-53ea-4cdc-84e5-9b1eeee46550";
        var asrCmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindSetAsrRuleMode,
            Target: asrGuid,
            ModeValue: 2,
            ExclusionKind: null,
            BackupId: null,
            Summary: "Set ASR Audit",
            Detail: asrGuid);
        overlay.CloseCommand.Execute(null);
        dispatch.Invoke(cockpit, [asrCmd, () => { }]);
        overlay.ConfirmCommand.Execute(null);
        await WaitUntilNotRunningAsync(overlay);

        Assert.Equal(DefenderPolicyActionKind.SetAsrRule, captured!.DefenderAction);
        Assert.Equal(asrGuid, captured.DefenderTarget);
    }

    [Fact]
    public async Task CockpitViewModel_DefenderAdvanced_CfaAndRollbackCommands_StripTargetAndPassValidation()
    {
        var overlay = new OverlayViewModel();
        var requests = new List<HelperRequest>();
        var cockpit = new CockpitViewModel(
            new StubSecurityReader(),
            new StubSystemMeter(),
            overlay,
            isInstalledBuild: true,
            executeDefenderPolicy: (approved, _) =>
            {
                requests.Add(approved.Request);
                return new HelperResponse(HelperStatus.Succeeded, BackupId: "def-bak-12345678");
            });

        // 1. ApplyCfaModeCommand passes "defender.cfa" as UI target; dispatcher MUST pass DefenderTarget == null.
        cockpit.DefenderAdvanced.SelectedCfaMode = CfaMode.AuditMode;
        cockpit.DefenderAdvanced.ApplyCfaModeCommand.Execute(null);
        Assert.True(overlay.IsOpen);
        overlay.ConfirmCommand.Execute(null);
        await WaitUntilNotRunningAsync(overlay);
        overlay.CloseCommand.Execute(null);

        Assert.Single(requests);
        Assert.Equal(DefenderPolicyActionKind.SetCfaMode, requests[0].DefenderAction);
        Assert.Null(requests[0].DefenderTarget);
        Assert.True(requests[0].Validate(out _));
        Assert.Equal("def-bak-12345678", cockpit.DefenderAdvanced.CfaBackupId);

        // 2. RollbackCfaCommand passes "defender.cfa" as UI target; dispatcher MUST pass DefenderTarget == null.
        cockpit.DefenderAdvanced.RollbackCfaCommand.Execute(null);
        Assert.True(overlay.IsOpen);
        overlay.ConfirmCommand.Execute(null);
        await WaitUntilNotRunningAsync(overlay);
        overlay.CloseCommand.Execute(null);

        Assert.Equal(2, requests.Count);
        Assert.Equal(DefenderPolicyActionKind.RollbackBackup, requests[1].DefenderAction);
        Assert.Null(requests[1].DefenderTarget);
        Assert.Equal("def-bak-12345678", requests[1].BackupId);
        Assert.True(requests[1].Validate(out _));

        // 3. RollbackAsrRuleCommand passes rule GUID as UI target; dispatcher MUST pass DefenderTarget == null.
        var asrDef = AsrCatalog.All[0];
        var asrRow = new AsrRuleRow(
            asrDef, AsrRuleMode.Audit, isConfigured: true, asrDef.Id, asrDef.Id,
            "Audit", App.Controls.Tone.Brand, "asr-bak-87654321", canMutate: true);
        cockpit.DefenderAdvanced.RollbackAsrRuleCommand.Execute(asrRow);
        Assert.True(overlay.IsOpen);
        overlay.ConfirmCommand.Execute(null);
        await WaitUntilNotRunningAsync(overlay);
        overlay.CloseCommand.Execute(null);

        Assert.Equal(3, requests.Count);
        Assert.Equal(DefenderPolicyActionKind.RollbackBackup, requests[2].DefenderAction);
        Assert.Null(requests[2].DefenderTarget);
        Assert.Equal("asr-bak-87654321", requests[2].BackupId);
        Assert.True(requests[2].Validate(out _));

        // 4. Invalid request must surface a visible StatusText error instead of silently returning.
        var dispatch = typeof(CockpitViewModel).GetMethod("DispatchDefenderUiPolicy", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var invalidCmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindRollback,
            Target: null,
            ModeValue: null,
            ExclusionKind: null,
            BackupId: "../escape",
            Summary: "Invalid rollback",
            Detail: "../escape");
        dispatch.Invoke(cockpit, [invalidCmd, () => { }]);
        Assert.False(overlay.IsOpen);
        Assert.True(cockpit.DefenderAdvanced.HasStatus);
    }

    [Fact]
    public void Toolbox_OpenOfficialRuntime_HandsOffToUninstallRuntimesTabAndHighlights()
    {
        var overlay = new OverlayViewModel();
        var uninstall = new UninstallViewModel(overlay);
        var firstRuntime = RuntimeDependencyCatalog.GetAllKnownRuntimes()[0];
        var toolbox = new ToolboxViewModel(
            overlay,
            executeRepairAction: null,
            isInstalledBuild: false,
            peAnalyzer: null,
            peSignatureInspector: null,
            fileLockFinder: null,
            fileHashVerifier: null,
            hashReputationClient: null,
            envPathManager: null,
            pickFile: null,
            backToMore: () => { },
            openOfficialRuntimes: id => uninstall.OpenOfficialRuntimes(id));

        var depRow = new PeDependencyRow(
            "VCRUNTIME140.dll", "Import", "Missing", App.Controls.Tone.Danger,
            "", firstRuntime.DisplayName, firstRuntime.WingetPackageId, true, firstRuntime.Id);
        toolbox.OpenOfficialRuntimeCommand.Execute(depRow);

        Assert.Equal(UninstallTab.Runtimes, uninstall.ActiveTab);
        Assert.Equal(firstRuntime.Id, uninstall.Runtimes.HighlightedRuntimeId);
        Assert.True(uninstall.Runtimes.SelectedRuntime?.IsHighlighted);
    }

    [Fact]
    public void Toolbox_ByokSave_PreservesKeyOnlyForSameHost()
    {
        var store = new FakeHashConfigStore();
        var toolbox = new ToolboxViewModel(
            new OverlayViewModel(),
            null, false, null, null, null, null, null, null, null, () => { },
            hashReputationStore: store,
            createHashReputationClient: _ => new HashReputationClient());

        // Initial save with key on host A.
        toolbox.ByokEnabled = true;
        toolbox.ByokEndpointUrl = "https://host-a.example/api/v3/files";
        toolbox.ByokProviderName = "TestProvider";
        toolbox.SaveByokConfig("secret-key-123");
        Assert.Equal("secret-key-123", store.LastSavedKey);

        // Save with null key on SAME scheme/host/port -> preserves key.
        toolbox.ByokEndpointUrl = "https://host-a.example/api/v3/other";
        toolbox.SaveByokConfig(null);
        Assert.Equal("secret-key-123", store.LastSavedKey);

        // Save with null key on DIFFERENT host -> MUST NOT forward old key!
        toolbox.ByokEndpointUrl = "https://host-b.example/api/v3/files";
        toolbox.SaveByokConfig(null);
        Assert.Null(store.LastSavedKey);

        // Clear wipes everything.
        toolbox.ClearByokConfigCommand.Execute(null);
        Assert.False(store.LastSavedEnabled);
        Assert.Null(store.Stored.ApiKey);
    }

    [Fact]
    public async Task Overlay_WinGetActionAndUserEnvPath_RouteThroughApprovalGate()
    {
        var overlay = new OverlayViewModel();
        var winget = new FakeWinGetService();
        var engine = new WinGetActionEngine(winget);

        overlay.RequestWinGetAction(
            new WinGetActionRequest(WinGetActionKind.Install, "Microsoft.VCRedist.2015+.x64", "VC++ 2015-2022"),
            engine.ExecuteAsync);
        Assert.True(overlay.IsOpen);
        overlay.ConfirmCommand.Execute(null);
        await WaitUntilNotRunningAsync(overlay);
        Assert.Equal(1, winget.InstallCalls);
        Assert.Equal("Microsoft.VCRedist.2015+.x64", winget.LastPackageId);
        overlay.CloseCommand.Execute(null);

        // UserEnvPathEngine backup-before-write + read-back verification.
        var envMgr = new FakeEnvPathManager();
        var backupFile = Path.Combine(_root.FullName, "user-path-backups.json");
        var userEngine = new UserEnvPathEngine(
            envMgr,
            raw => envMgr.UserPath = raw,
            () => envMgr.UserPath,
            backupFile);

        overlay.RequestUserEnvPathChange(
            new UserEnvPathChangeRequest(@"C:\Existing", RestoreBackupId: null, Note: "clean"),
            "Clean PATH",
            [new ResultLine("PATH", "clean")],
            userEngine.Execute);
        Assert.True(overlay.IsOpen);
        overlay.ConfirmCommand.Execute(null);
        await WaitUntilNotRunningAsync(overlay);
        Assert.Equal(@"C:\Existing", envMgr.UserPath);
        Assert.True(File.Exists(backupFile));
    }

    [Fact]
    public void Toolbox_PortableBuild_BlocksMachineEnvPathAndHostsMutations()
    {
        var hostsPath = Path.Combine(_root.FullName, "hosts");
        File.WriteAllText(hostsPath, "127.0.0.1 localhost\r\n");
        var hostsMgr = new HostsEditorManager(hostsPath, Path.Combine(_root.FullName, "hosts-bak"));
        var envMgr = new FakeEnvPathManager();

        var toolbox = new ToolboxViewModel(
            new OverlayViewModel(),
            executeRepairAction: null,
            isInstalledBuild: false,
            peAnalyzer: null,
            peSignatureInspector: null,
            fileLockFinder: null,
            fileHashVerifier: null,
            hashReputationClient: null,
            envPathManager: envMgr,
            pickFile: null,
            backToMore: () => { },
            executeMachineEnvPath: null,
            executeHosts: null,
            userEnvPathEngine: null,
            hostsEditorManager: hostsMgr);

        Assert.False(toolbox.CanExecuteMachineEnvPath);
        Assert.False(toolbox.CanExecuteHosts);
        Assert.True(toolbox.ShowHostsPortableHint);

        toolbox.SelectTabCommand.Execute(ToolboxTab.Hosts);
        Assert.Single(toolbox.HostsEntries);
        toolbox.SaveHostsCommand.Execute(null); // Must no-op on portable build.
    }

    [Fact]
    public void Toolbox_HostsCriticalDomain_BlocksSaveWithoutExplicitOverride()
    {
        var overlay = new OverlayViewModel();
        var hostsPath = Path.Combine(_root.FullName, "hosts");
        File.WriteAllText(hostsPath, "127.0.0.1 localhost\r\n");
        var hostsMgr = new HostsEditorManager(hostsPath, Path.Combine(_root.FullName, "hosts-bak"));
        var helperCalls = 0;

        var toolbox = new ToolboxViewModel(
            overlay,
            executeRepairAction: null,
            isInstalledBuild: true,
            peAnalyzer: null,
            peSignatureInspector: null,
            fileLockFinder: null,
            fileHashVerifier: null,
            hashReputationClient: null,
            envPathManager: null,
            pickFile: null,
            backToMore: () => { },
            executeHosts: (_, _) =>
            {
                helperCalls++;
                return new HelperResponse(HelperStatus.Succeeded);
            },
            hostsEditorManager: hostsMgr);

        toolbox.SelectTabCommand.Execute(ToolboxTab.Hosts);
        toolbox.NewHostsIp = "0.0.0.0";
        toolbox.NewHostsDomains = "windowsupdate.microsoft.com";
        toolbox.AddHostsEntryCommand.Execute(null);

        Assert.True(toolbox.HostsHasCriticalWarnings);
        Assert.False(toolbox.HostsAllowCriticalOverride);

        toolbox.SaveHostsCommand.Execute(null);
        Assert.False(overlay.IsOpen);
        Assert.Equal(0, helperCalls);

        // Explicit opt-in override allows proposing through Overlay/ApprovalGate.
        toolbox.HostsAllowCriticalOverride = true;
        toolbox.SaveHostsCommand.Execute(null);
        Assert.True(overlay.IsOpen);
    }

    [Fact]
    public async Task BoostViewModel_ToggleDetails_LoadsProcessDetailInspectorLazily()
    {
        var proc = new ProcessInstance(4242, DateTime.UtcNow, "demoapp.exe", @"C:\Apps\Demo\demoapp.exe", 1024 * 1024, true);
        var inspector = new FakeProcessDetailInspector(new ProcessDetailInfo(
            4242, 1000, "demoapp.exe", @"C:\Apps\Demo\demoapp.exe", "demoapp.exe --sample",
            "explorer.exe", "ValidMicrosoft", DateTimeOffset.UtcNow, 1024 * 1024, false));
        var boost = new BoostViewModel(
            new OverlayViewModel(),
            new FakeProcessReader([proc]),
            (_, _, _, _) => new ProcessCloseSummary(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, false, 0, 0, 0, []),
            currentPid: 9999,
            ancestors: _ => new HashSet<int>(),
            detailInspector: inspector);

        var row = Assert.Single(boost.Rows);
        Assert.True(row.HasDetailsToggle);
        Assert.Equal(0, inspector.Calls);

        await boost.ToggleDetailsCommand.ExecuteAsync(row);
        Assert.True(row.IsExpanded);
        Assert.Equal(1, inspector.Calls);
        Assert.Equal(4242, inspector.LastPid);
        Assert.Equal("ValidMicrosoft", row.DetailsSignatureText);
        Assert.Contains("explorer.exe", row.DetailsParentText);
    }

    [Fact]
    public void AppSettings_YaraXRulesPath_RoundTripsThroughSettingsStore()
    {
        var path = Path.Combine(_root.FullName, "settings.json");
        var store = new SettingsStore(path);
        var expected = @"C:\Rules\custom.yar";
        var saved = store.Save(new AppSettings { YaraXRulesPath = expected });
        Assert.True(saved);
        var loaded = store.Load();
        Assert.Equal(expected, loaded.YaraXRulesPath);
    }

    [Fact]
    public void DefenderAdvanced_AllDynamicKeys_ExistInAllFourResxFiles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "openPCManager.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var resDir = Path.Combine(dir!.FullName, "src", "OpenPCManager.App", "Resources");
        string[] resxFiles = ["Strings.resx", "Strings.zh-Hans.resx", "Strings.zh-Hant.resx", "Strings.de.resx"];

        var requiredKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in AsrCatalog.All)
        {
            requiredKeys.Add(rule.NameKey);
            requiredKeys.Add(rule.DescriptionKey);
        }

        foreach (var field in typeof(CfaPolicy).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.IsLiteral && field.GetRawConstantValue() is string key && key.StartsWith("cfa.", StringComparison.Ordinal))
            {
                requiredKeys.Add(key);
            }
        }

        foreach (var field in typeof(DefenderExclusionPolicy).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.IsLiteral && field.GetRawConstantValue() is string key && key.StartsWith("exclusion.", StringComparison.Ordinal))
            {
                requiredKeys.Add(key);
            }
        }

        Assert.True(requiredKeys.Count >= 39);

        foreach (var file in resxFiles)
        {
            var doc = System.Xml.Linq.XDocument.Load(Path.Combine(resDir, file));
            var existing = doc.Root!.Elements("data")
                .Select(e => e.Attribute("name")?.Value)
                .Where(n => !string.IsNullOrEmpty(n))
                .ToHashSet(StringComparer.Ordinal);
            var missing = requiredKeys.Where(k => !existing.Contains(k)).ToList();
            Assert.True(missing.Count == 0, $"{file} missing Defender keys: {string.Join(", ", missing)}");
        }
    }

    [Fact]
    public async Task Cockpit_BentoHub_NavigationAndBadges_ReflectBuildAndState()
    {
        var portable = new CockpitViewModel(new StubSecurityReader(), new StubSystemMeter(), isInstalledBuild: false);
        Assert.True(portable.IsOverviewTab);
        Assert.False(portable.IsSubView);
        Assert.Equal(Tone.Neutral, portable.HubPolicyTone);
        Assert.Equal(Loc.Get("Cockpit_HubReadOnly"), portable.HubPolicyBadge);

        var installed = new CockpitViewModel(new HealthySecurityReader(), new StubSystemMeter(), isInstalledBuild: true);
        Assert.Equal(Tone.Brand, installed.HubPolicyTone);
        Assert.Equal(Loc.Get("Cockpit_HubPolicyRollback"), installed.HubPolicyBadge);

        await installed.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Good, installed.HubProtectionTone);
        Assert.Equal(Loc.Get("Cockpit_HubStatusAllGood"), installed.HubProtectionBadge);

        installed.OpenScanTabCommand.Execute(null);
        Assert.True(installed.IsScanTab && installed.IsSubView && !installed.IsDefenderAdvancedTab);
        installed.OpenProtectionTabCommand.Execute(null);
        Assert.True(installed.IsProtectionTab && installed.IsSubView);
        installed.OpenBaselineTabCommand.Execute(null);
        Assert.True(installed.IsBaselineTab && installed.IsSubView);
        installed.OpenHardeningTabCommand.Execute(null);
        Assert.True(installed.IsHardeningTab && installed.IsSubView && !installed.IsDefenderAdvancedTab);
        installed.OpenPolicyTabCommand.Execute(null);
        Assert.True(installed.IsPolicyTab && installed.IsSubView && installed.IsDefenderAdvancedTab);
        installed.OpenAuditTabCommand.Execute(null);
        Assert.True(installed.IsAuditTab && installed.IsSubView && installed.IsDefenderAdvancedTab);
        installed.BackToHubCommand.Execute(null);
        Assert.True(installed.IsOverviewTab && !installed.IsSubView);
    }

    private sealed class HealthySecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new()
        {
            Antivirus = [new("Microsoft Defender Antivirus", AntivirusState.On, true)],
            AntivirusHealthy = true,
            FirewallHealthy = true,
            Defender = new()
            {
                Active = true,
                RealTime = true,
                SignatureAgeDays = 1,
                TamperProtected = true,
                Pua = ProtectionMode.On,
                NetworkProtection = ProtectionMode.Off,
                FolderAccess = ProtectionMode.Off,
            },
            SmartScreen = true,
            Uac = true,
            DaysSinceUpdate = 3,
            SecureBoot = true,
            RemoteDesktop = false,
            Threats = [],
        };
    }

    [Fact]
    public void DynamicUiEnumAndCatalogKeys_ExistInAllFourResxFiles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "openPCManager.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var resDir = Path.Combine(dir!.FullName, "src", "OpenPCManager.App", "Resources");
        string[] resxFiles = ["Strings.resx", "Strings.zh-Hans.resx", "Strings.zh-Hant.resx", "Strings.de.resx"];

        var required = new List<string>
        {
            "Runtime_PrivateAppDllTitle",
            "Runtime_Guidance_VcRedist",
            "Runtime_Guidance_DirectX",
            "Runtime_Guidance_WebView2",
            "Runtime_Guidance_DotNet",
            "Runtime_Guidance_PrivateDll",
            "MultiAv_PeScorerBadge",
            "MultiAv_Name_PeHeuristic",
            "MultiAv_Desc_LokiRs",
            "MultiAv_Desc_SylvodeSd",
            "MultiAv_Desc_ClamAv",
            "MultiAv_Desc_YaraX",
            "MultiAv_Desc_PeHeuristic",
            "DefAdv_ValidationRejected",
            "DefAdv_Arch64Bit",
            "Toolbox_PeArchInvalid",
            "Toolbox_PeKindImport",
            "Toolbox_PeKindDelay",
            "Toolbox_RegDeleteKey",
            "Toolbox_RegValueCount",
            "Toolbox_EnvOk",
            "Toolbox_EnvChars",
            "Toolbox_EnvMachinePath",
            "Toolbox_EnvUserPath",
            "Toolbox_HostsActiveCount",
            "Services_StartBoot",
            "Services_StartSystem",
            "Services_Paused",
        };
        required.AddRange(Enum.GetNames<VbsStatus>().Select(n => "Cockpit_Vbs_" + n));
        required.AddRange(Enum.GetNames<AuthenticodeStatus>().Select(n => "Authenticode_" + n));
        required.AddRange(Enum.GetNames<PeDependencyStatus>().Select(n => "Toolbox_PeDepStatus_" + n));
        required.AddRange(Enum.GetNames<RegRiskLevel>().Select(n => "Toolbox_RegRisk_" + n));
        required.AddRange(Enum.GetNames<EnvPathEntryIssue>().Where(n => n != nameof(EnvPathEntryIssue.None)).Select(n => "Toolbox_EnvIssue_" + n));
        required.AddRange(Enum.GetNames<FirewallRiskLevel>().Select(n => "FirewallRisk_" + n));
        required.AddRange(Enum.GetNames<WindowPickerRefusalReason>().Select(n => "Popups_PickerReason_" + n));
        required.AddRange(Enum.GetNames<DefenderPolicyChangeStatus>().Select(n => "DefenderPolicyStatus_" + n));
        required.AddRange(Enum.GetNames<EngineFindingSeverity>().Select(n => "MultiAv_Sev_" + n));
        required.AddRange(Enum.GetNames<WinGetAvailabilityStatus>().Select(n => "WinGetAvail_" + n));
        required.AddRange(Enum.GetNames<HashReputationStatus>().Select(n => "Toolbox_HashRepStatus_" + n));

        foreach (var file in resxFiles)
        {
            var doc = System.Xml.Linq.XDocument.Load(Path.Combine(resDir, file));
            var existing = doc.Root!.Elements("data")
                .Select(e => e.Attribute("name")?.Value)
                .Where(n => !string.IsNullOrEmpty(n))
                .ToHashSet(StringComparer.Ordinal);
            var missing = required.Where(k => !existing.Contains(k)).ToList();
            Assert.True(missing.Count == 0, $"{file} missing UI i18n keys: {string.Join(", ", missing)}");
        }
    }

    [Fact]
    public void EnvPathManager_AnalyzeRaw_DistinguishesPreservedIssuesFromMissing()
    {
        var raw = string.Join(
            ';',
            @"C:\RealBin",
            @"C:\RealBin\",
            @"C:\DeniedBin",
            @"\\fileserver\tools",
            @"Z:\UnmountedTools",
            @"%MISSING_SDK%\bin",
            @"C:\DefinitelyGone",
            @"relative\bin");

        var diag = EnvPathManager.AnalyzeRaw(
            EnvPathScope.User,
            raw,
            expandVariables: s => s,
            directoryProbe: p => p switch
            {
                @"C:\RealBin" or @"C:\RealBin\" => EnvPathDirectoryProbeResult.Exists,
                @"C:\DeniedBin" => EnvPathDirectoryProbeResult.AccessDenied,
                @"\\fileserver\tools" => EnvPathDirectoryProbeResult.NetworkPath,
                @"Z:\UnmountedTools" => EnvPathDirectoryProbeResult.UnmountedDrive,
                _ => EnvPathDirectoryProbeResult.NotFound,
            });

        Assert.Equal(EnvPathEntryIssue.None, diag.Entries[0].Issues);
        Assert.False(diag.Entries[0].IsSafeAutoCleanCandidate);

        Assert.Equal(EnvPathEntryIssue.Duplicate, diag.Entries[1].Issues);
        Assert.True(diag.Entries[1].IsSafeAutoCleanCandidate);

        Assert.Equal(EnvPathEntryIssue.AccessDenied, diag.Entries[2].Issues);
        Assert.False(diag.Entries[2].IsSafeAutoCleanCandidate);

        Assert.Equal(EnvPathEntryIssue.NetworkPath, diag.Entries[3].Issues);
        Assert.False(diag.Entries[3].IsSafeAutoCleanCandidate);

        Assert.Equal(EnvPathEntryIssue.UnmountedDrive, diag.Entries[4].Issues);
        Assert.False(diag.Entries[4].IsSafeAutoCleanCandidate);

        Assert.Equal(EnvPathEntryIssue.UnexpandedVariable, diag.Entries[5].Issues);
        Assert.False(diag.Entries[5].IsSafeAutoCleanCandidate);

        Assert.Equal(EnvPathEntryIssue.MissingDirectory, diag.Entries[6].Issues);
        Assert.True(diag.Entries[6].IsSafeAutoCleanCandidate);

        Assert.Equal(EnvPathEntryIssue.RelativePath, diag.Entries[7].Issues);
        Assert.False(diag.Entries[7].IsSafeAutoCleanCandidate);
    }

    [Fact]
    public void EnvPathManager_CreateBackup_RotatesUnderSizeLimitAndVerifiesReadBack()
    {
        var backupFile = Path.Combine(_root.FullName, "rotate-backups.json");
        var largeChinesePath = new string('中', 32_000);
        var currentPath = largeChinesePath;
        var mgr = new EnvPathManager(
            readPath: _ => currentPath,
            writePath: (_, val) => currentPath = val);

        EnvPathBackupResult? last = null;
        for (var i = 0; i < 35; i++)
        {
            currentPath = $"{largeChinesePath}_{i}";
            last = mgr.CreateBackup(EnvPathScope.User, backupFile, $"backup-{i}");
            Assert.True(last.Succeeded, last.Error);
        }

        var info = new FileInfo(backupFile);
        Assert.True(info.Length <= EnvPathManager.MaxBackupFileBytes);
        Assert.True(mgr.TryLoadBackups(backupFile, out var loaded, out var err), err);
        Assert.Contains(loaded, r => r.BackupId == last!.Record!.BackupId);

        currentPath = @"C:\Modified";
        var rb = mgr.Rollback(backupFile, last!.Record!.BackupId);
        Assert.True(rb.Succeeded, rb.Error);
        Assert.Equal($"{largeChinesePath}_34", currentPath);

        // Single record exceeding 5 MB must fail closed without destroying the existing backup store.
        var preBytes = File.ReadAllBytes(backupFile);
        currentPath = new string('x', (int)EnvPathManager.MaxBackupFileBytes + 1024);
        var tooBig = mgr.CreateBackup(EnvPathScope.User, backupFile, "too-big");
        Assert.False(tooBig.Succeeded);
        Assert.True(preBytes.SequenceEqual(File.ReadAllBytes(backupFile)));
    }

    [Fact]
    public void NetworkRepairManager_HasExternalProxyConflict_DetectsAllFiveFieldChanges()
    {
        var now = DateTimeOffset.UtcNow;
        var backup = new NetworkProxyBackupRecord(
            now,
            HadProxyEnable: true, ProxyEnable: 1,
            HadProxyServer: true, ProxyServer: "127.0.0.1:7890",
            HadProxyOverride: true, ProxyOverride: "localhost;<local>",
            HadAutoConfigUrl: false, AutoConfigUrl: null,
            HadAutoDetect: true, AutoDetect: 0);

        var cleanAfterDisable = backup with { ProxyEnable = 0 };
        Assert.False(NetworkRepairManager.HasExternalProxyConflict(backup, cleanAfterDisable));

        Assert.True(NetworkRepairManager.HasExternalProxyConflict(backup, cleanAfterDisable with { ProxyEnable = 1 }));
        Assert.True(NetworkRepairManager.HasExternalProxyConflict(backup, cleanAfterDisable with { AutoConfigUrl = "http://pac/a.pac", HadAutoConfigUrl = true }));
        Assert.True(NetworkRepairManager.HasExternalProxyConflict(backup, cleanAfterDisable with { ProxyServer = "127.0.0.1:9999" }));
        Assert.True(NetworkRepairManager.HasExternalProxyConflict(backup, cleanAfterDisable with { ProxyOverride = "*.local" }));
        Assert.True(NetworkRepairManager.HasExternalProxyConflict(backup, cleanAfterDisable with { AutoDetect = 1 }));
    }

    [Fact]
    public void ToolboxViewModel_BuildEnvPathDiffLines_ReportsRemovedDuplicatesAndAddedEntries()
    {
        var oldRaw = @"C:\Win;C:\Old;C:\Win";
        var newRaw = @"C:\Win;C:\New";
        var lines = ToolboxViewModel.BuildEnvPathDiffLines("HKCU\\Environment\\Path", oldRaw, newRaw);

        Assert.Contains(lines, l => l.Name == @"- C:\Old");
        Assert.Contains(lines, l => l.Name == @"- C:\Win");
        Assert.Contains(lines, l => l.Name == @"+ C:\New");
        Assert.DoesNotContain(lines, l => l.Name == @"+ C:\Win");
    }

    [Fact]
    public async Task SystemCleanViewModel_RefreshAsync_SurfacesIoExceptionInsteadOfSwallowing()
    {
        var vm = new SystemCleanViewModel(new OverlayViewModel(), new ThrowingSystemCacheReader());
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.HasLastStatus);
        Assert.Contains("boom-io-failure", vm.LastStatusText, StringComparison.Ordinal);
    }

    private sealed class ThrowingSystemCacheReader : ISystemCacheReader
    {
        public SystemCacheSnapshot ReadEstimate(bool canExecuteElevated) =>
            throw new IOException("boom-io-failure");
    }

    private static async Task WaitUntilNotRunningAsync(OverlayViewModel overlay)
    {
        for (var i = 0; i < 200 && overlay.IsRunning; i++)
        {
            await Task.Delay(10);
        }
    }
}
