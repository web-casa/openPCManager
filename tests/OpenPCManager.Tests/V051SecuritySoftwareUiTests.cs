using OpenPCManager.App.ViewModels;
using OpenPCManager.Core.Diagnostics;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Uninstall;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class V051SecuritySoftwareUiTests
{
    private sealed class FakeWinGetService : IWinGetService
    {
        public int AvailabilityCalls { get; private set; }
        public int CheckCalls { get; private set; }
        public int UpgradeCalls { get; private set; }
        public WinGetAvailability Availability { get; set; } = new(WinGetAvailabilityStatus.Available, @"C:\Windows\System32\winget.exe");
        public WinGetCheckResult CheckResult { get; set; } = new(true, [], 0, "");

        public WinGetAvailability GetAvailability()
        {
            AvailabilityCalls++;
            return Availability;
        }

        public Task<WinGetCheckResult> CheckUpgradesAsync(CancellationToken cancel = default)
        {
            CheckCalls++;
            return Task.FromResult(CheckResult);
        }

        public Task<WinGetUpgradeResult> UpgradePackageAsync(string packageId, CancellationToken cancel = default)
        {
            UpgradeCalls++;
            return Task.FromResult(new WinGetUpgradeResult(true, packageId, 0, "", ""));
        }
    }

    private sealed class FakeDefenderAdvancedReader(DefenderAdvancedSnapshot snapshot) : IDefenderAdvancedReader
    {
        public Task<DefenderExclusionAudit> ReadExclusionsAsync(CancellationToken cancel = default) => Task.FromResult(snapshot.Exclusions);
        public Task<IReadOnlyList<AsrRuleStatus>> ReadAsrRulesAsync(CancellationToken cancel = default) => Task.FromResult(snapshot.AsrRules);
        public Task<CfaStatus> ReadCfaStatusAsync(CancellationToken cancel = default) => Task.FromResult(snapshot.Cfa);
        public Task<ExtendedSecurityBaseline> ReadExtendedBaselineAsync(CancellationToken cancel = default) => Task.FromResult(snapshot.Baseline);
        public Task<DefenderAdvancedSnapshot> ReadAllAsync(CancellationToken cancel = default) => Task.FromResult(snapshot);
    }

    private sealed class FakeEventLogReader(DefenderEventLogSnapshot snapshot) : IDefenderEventLogReader
    {
        public Task<DefenderEventLogSnapshot> ReadRecentAsync(int maxEvents = DefenderEventClassifier.DefaultMaxEvents, CancellationToken cancel = default)
            => Task.FromResult(snapshot);
    }

    private sealed class FakePersistenceAuditor(PersistenceAuditSnapshot snapshot) : IPersistenceAuditor
    {
        public Task<PersistenceAuditSnapshot> AuditAsync(int maxExtensions = 500, CancellationToken cancel = default)
            => Task.FromResult(snapshot);
    }

    private static DefenderAdvancedSnapshot BuildSampleSnapshot(
        bool exclusionsAvailable = true,
        bool asrAvailable = true,
        bool cfaAvailable = true)
    {
        var now = DateTimeOffset.UtcNow;
        var exclusions = exclusionsAvailable
            ? DefenderExclusionPolicy.Audit(
                paths: [@"C:\Users\Test\Downloads", @"D:\Builds\MyApp"],
                extensions: [".exe"],
                processes: ["powershell.exe"],
                ipAddresses: [],
                isAvailable: true,
                readAtUtc: now)
            : DefenderExclusionPolicy.Audit(null, null, null, null, isAvailable: false, accessDenied: true, unavailableReason: "Denied", readAtUtc: now);

        var asrRules = AsrCatalog.All
            .Select(r => new AsrRuleStatus(
                r,
                asrAvailable
                    ? (r.Guid == AsrCatalog.LsassCredentialTheftGuid ? AsrRuleMode.Audit : AsrRuleMode.Disabled)
                    : AsrRuleMode.Unknown,
                IsConfigured: asrAvailable && r.Guid == AsrCatalog.LsassCredentialTheftGuid))
            .ToList();

        var cfa = cfaAvailable
            ? CfaPolicy.BuildStatus(
                CfaMode.AuditMode,
                protectedFolders: [@"C:\Users\Test\Documents"],
                allowedApps: [@"C:\Program Files\App\tool.exe"],
                isAvailable: true,
                readAtUtc: now)
            : new CfaStatus(false, true, CfaMode.Unknown, [], [], now, "Denied");

        var baseline = new ExtendedSecurityBaseline(
            new DeviceGuardStatus(false, false, VbsStatus.Unknown, null, null, null, null, [], []),
            new BitLockerBaseline(false, false, []),
            new SmartScreenBaseline(false, null, null, null),
            new LsaProtectionBaseline(false, null, null, null),
            now);

        return new DefenderAdvancedSnapshot(exclusions, asrRules, asrAvailable, !asrAvailable, cfa, baseline, now, asrAvailable ? null : "Denied");
    }

    [Fact]
    public void DefenderAdvanced_PortableMode_DisablesMutationsAndBlocksDispatch()
    {
        var dispatched = new List<DefenderUiPolicyCommand>();
        var vm = new DefenderAdvancedViewModel(
            dispatchPolicyAction: (cmd, _) => dispatched.Add(cmd),
            isInstalledBuild: false);

        vm.ApplyAdvancedSnapshot(BuildSampleSnapshot());
        vm.SetBackupId(AsrCatalog.LsassCredentialTheftGuid, "bk-asr-1");
        vm.SetBackupId("defender.cfa", "bk-cfa-1");

        Assert.False(vm.CanMutate);
        Assert.True(vm.IsReadOnlyPortable);
        Assert.NotEmpty(vm.PortableBannerText);
        Assert.False(vm.CanRollbackLast);
        Assert.False(vm.CanRollbackCfa);

        var excl = vm.Exclusions[0];
        var rule = vm.AsrRules.First(r => r.Guid == AsrCatalog.LsassCredentialTheftGuid);
        var folder = vm.CfaProtectedFolders[0];
        var app = vm.CfaAllowedApps[0];

        Assert.False(excl.CanRemove);
        Assert.False(rule.CanApply);
        Assert.False(rule.CanRollback);
        Assert.False(folder.CanRemove);
        Assert.False(app.CanRemove);

        Assert.False(vm.RemoveExclusionCommand.CanExecute(excl));
        Assert.False(vm.ApplyAsrRuleCommand.CanExecute(rule));
        Assert.False(vm.RollbackAsrRuleCommand.CanExecute(rule));
        Assert.False(vm.ApplyCfaModeCommand.CanExecute(null));
        Assert.False(vm.RollbackCfaCommand.CanExecute(null));
        Assert.False(vm.AddCfaFolderCommand.CanExecute(null));
        Assert.False(vm.RemoveCfaFolderCommand.CanExecute(folder));
        Assert.False(vm.AddCfaAppCommand.CanExecute(null));
        Assert.False(vm.RemoveCfaAppCommand.CanExecute(app));
        Assert.False(vm.RollbackCommand.CanExecute("bk-asr-1"));

        // Even calling Execute directly must not dispatch.
        vm.RemoveExclusionCommand.Execute(excl);
        vm.ApplyAsrRuleCommand.Execute(rule);
        vm.ApplyCfaModeCommand.Execute(null);
        vm.RollbackCommand.Execute("bk-asr-1");
        Assert.Empty(dispatched);
    }

    [Fact]
    public void DefenderAdvanced_InstalledWithoutDispatcher_RemainsReadOnly()
    {
        var vm = new DefenderAdvancedViewModel(dispatchPolicyAction: null, isInstalledBuild: true);
        Assert.False(vm.CanMutate);
        Assert.True(vm.IsReadOnlyPortable);
    }

    [Fact]
    public void DefenderAdvanced_InstalledMode_DispatchesExactPolicyCommands()
    {
        var dispatched = new List<DefenderUiPolicyCommand>();
        var vm = new DefenderAdvancedViewModel(
            dispatchPolicyAction: (cmd, _) => dispatched.Add(cmd),
            isInstalledBuild: true,
            getBackupId: id => id == AsrCatalog.LsassCredentialTheftGuid ? "bk-lsass" : null);

        vm.ApplyAdvancedSnapshot(BuildSampleSnapshot());
        vm.SetBackupId("defender.cfa", "bk-cfa");

        Assert.True(vm.CanMutate);
        Assert.False(vm.IsReadOnlyPortable);
        Assert.Equal(string.Empty, vm.PortableBannerText);
        Assert.Equal(AsrCatalog.All.Count, vm.AsrRules.Count);

        // 1. ASR Set + Rollback
        var lsass = vm.AsrRules.First(r => r.Guid == AsrCatalog.LsassCredentialTheftGuid);
        lsass.SelectedMode = AsrRuleMode.Block;
        vm.ApplyAsrRuleCommand.Execute(lsass);
        Assert.Equal(DefenderUiPolicyCommand.KindSetAsrRuleMode, dispatched[^1].Kind);
        Assert.Equal(AsrCatalog.LsassCredentialTheftGuid, dispatched[^1].Target);
        Assert.Equal((int)AsrRuleMode.Block, dispatched[^1].ModeValue);

        Assert.True(lsass.CanRollback);
        vm.RollbackAsrRuleCommand.Execute(lsass);
        Assert.Equal(DefenderUiPolicyCommand.KindRollback, dispatched[^1].Kind);
        Assert.Equal(AsrCatalog.LsassCredentialTheftGuid, dispatched[^1].Target);
        Assert.Equal("bk-lsass", dispatched[^1].BackupId);

        // 2. CFA Mode + Rollback
        vm.SelectedCfaMode = CfaMode.Enabled;
        vm.ApplyCfaModeCommand.Execute(null);
        Assert.Equal(DefenderUiPolicyCommand.KindSetCfaMode, dispatched[^1].Kind);
        Assert.Equal((int)CfaMode.Enabled, dispatched[^1].ModeValue);

        vm.RollbackCfaCommand.Execute(null);
        Assert.Equal(DefenderUiPolicyCommand.KindRollback, dispatched[^1].Kind);
        Assert.Equal("defender.cfa", dispatched[^1].Target);
        Assert.Equal("bk-cfa", dispatched[^1].BackupId);

        // 3. CFA Protected Folder Add/Remove (+ validation rejects drive root)
        var countBeforeInvalid = dispatched.Count;
        vm.NewCfaFolderPath = @"C:\";
        vm.AddCfaFolderCommand.Execute(null);
        Assert.Equal(countBeforeInvalid, dispatched.Count);
        Assert.True(vm.HasCfaValidationMessage);

        vm.NewCfaFolderPath = @"D:\Projects\";
        vm.AddCfaFolderCommand.Execute(null);
        Assert.Equal(DefenderUiPolicyCommand.KindAddCfaProtectedFolder, dispatched[^1].Kind);
        Assert.Equal(@"D:\Projects", dispatched[^1].Target);
        Assert.False(vm.HasCfaValidationMessage);

        vm.RemoveCfaFolderCommand.Execute(vm.CfaProtectedFolders[0]);
        Assert.Equal(DefenderUiPolicyCommand.KindRemoveCfaProtectedFolder, dispatched[^1].Kind);
        Assert.Equal(@"C:\Users\Test\Documents", dispatched[^1].Target);

        // 4. CFA Allowed App Add/Remove (+ validation rejects non-exe)
        countBeforeInvalid = dispatched.Count;
        vm.NewCfaAppPath = @"C:\Tools\readme.txt";
        vm.AddCfaAppCommand.Execute(null);
        Assert.Equal(countBeforeInvalid, dispatched.Count);
        Assert.True(vm.HasCfaValidationMessage);

        vm.NewCfaAppPath = @"C:\Tools\backup.exe";
        vm.AddCfaAppCommand.Execute(null);
        Assert.Equal(DefenderUiPolicyCommand.KindAddCfaAllowedApp, dispatched[^1].Kind);
        Assert.Equal(@"C:\Tools\backup.exe", dispatched[^1].Target);

        vm.RemoveCfaAppCommand.Execute(vm.CfaAllowedApps[0]);
        Assert.Equal(DefenderUiPolicyCommand.KindRemoveCfaAllowedApp, dispatched[^1].Kind);
        Assert.Equal(@"C:\Program Files\App\tool.exe", dispatched[^1].Target);

        // 5. Exclusion Removal
        var exeExcl = vm.Exclusions.First(e => e.Kind == DefenderExclusionKind.Extension);
        vm.RemoveExclusionCommand.Execute(exeExcl);
        Assert.Equal(DefenderUiPolicyCommand.KindRemoveExclusion, dispatched[^1].Kind);
        Assert.Equal(DefenderExclusionKind.Extension, dispatched[^1].ExclusionKind);
        Assert.Equal(".exe", dispatched[^1].Target);

        // 6. Global Rollback
        vm.SetLastBackupId("bk-global-9");
        vm.RollbackCommand.Execute(null);
        Assert.Equal(DefenderUiPolicyCommand.KindRollback, dispatched[^1].Kind);
        Assert.Equal("bk-global-9", dispatched[^1].BackupId);
    }

    [Fact]
    public void DefenderAdvanced_UnreadablePersistenceAndUnavailableSurfaces_ShowQuestionMarkNotZero()
    {
        var vm = new DefenderAdvancedViewModel();
        vm.ApplyAdvancedSnapshot(BuildSampleSnapshot(exclusionsAvailable: false, asrAvailable: false, cfaAvailable: false));
        vm.ApplyEventsSnapshot(new DefenderEventLogSnapshot(false, true, [], DateTimeOffset.UtcNow, "Denied"));
        vm.ApplyPersistenceSnapshot(new PersistenceAuditSnapshot(
            DateTimeOffset.UtcNow,
            IfeoEntries: [],
            IfeoReadable: false,
            RootCertificates: [],
            RootCertificatesReadable: false,
            BrowserExtensions: [],
            BrowserExtensionsReadable: false));

        Assert.Equal("?", vm.ExclusionsCountText);
        Assert.Equal("?", vm.AsrEnabledCountText);
        Assert.Equal("?", vm.CurrentCfaModeText);
        Assert.Equal("?", vm.CfaFoldersCountText);
        Assert.Equal("?", vm.CfaAppsCountText);
        Assert.Equal("?", vm.EventsCountText);
        Assert.Equal("?", vm.IfeoCountText);
        Assert.Equal("?", vm.RootCertsCountText);
        Assert.Equal("?", vm.BrowserExtensionsCountText);
        Assert.False(vm.IfeoReadable);
        Assert.False(vm.RootCertificatesReadable);
        Assert.False(vm.BrowserExtensionsReadable);

        // Readable empty surfaces legitimately show "0".
        vm.ApplyPersistenceSnapshot(new PersistenceAuditSnapshot(
            DateTimeOffset.UtcNow,
            IfeoEntries: [],
            IfeoReadable: true,
            RootCertificates: [],
            RootCertificatesReadable: true,
            BrowserExtensions: [],
            BrowserExtensionsReadable: true));
        Assert.Equal("0", vm.IfeoCountText);
        Assert.Equal("0", vm.RootCertsCountText);
        Assert.Equal("0", vm.BrowserExtensionsCountText);
    }

    [Fact]
    public async Task DefenderAdvanced_RefreshAndSearchFilters_WorkCleanly()
    {
        var now = DateTimeOffset.UtcNow;
        var eventsSnapshot = new DefenderEventLogSnapshot(
            true,
            false,
            [
                new DefenderEventEntry(1, 1121, DefenderEventKind.AsrBlock, now, "Warning", "Blocked macro", "winword.exe", @"C:\a.docm", AsrCatalog.OfficeMacroWin32ApiGuid),
                new DefenderEventEntry(2, 1123, DefenderEventKind.CfaBlock, now, "Warning", "Blocked write", "evil.exe", @"C:\Users\Test\Documents\x", null),
                new DefenderEventEntry(3, 5007, DefenderEventKind.ConfigChange, now, "Information", "Config updated", null, null, null),
            ],
            now);

        var persistence = new PersistenceAuditSnapshot(
            now,
            [new IfeoEntry("notepad.exe", @"C:\dbg.exe", false, @"HKLM\...\notepad.exe")],
            true,
            [],
            true,
            [],
            true);

        var vm = new DefenderAdvancedViewModel(
            reader: new FakeDefenderAdvancedReader(BuildSampleSnapshot()),
            eventLogReader: new FakeEventLogReader(eventsSnapshot),
            persistenceAuditor: new FakePersistenceAuditor(persistence));

        await vm.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal("4", vm.ExclusionsCountText);
        Assert.Equal("1", vm.AsrEnabledCountText);
        Assert.Equal("3", vm.EventsCountText);
        Assert.Equal("1", vm.IfeoCountText);
        Assert.Equal("0", vm.RootCertsCountText);
        Assert.Equal("0", vm.BrowserExtensionsCountText);

        // Exclusion search filtering
        vm.ExclusionSearchText = "powershell";
        var filteredExcl = Assert.Single(vm.Exclusions);
        Assert.Equal("powershell.exe", filteredExcl.Value);
        vm.ExclusionSearchText = "no-such-exclusion";
        Assert.Empty(vm.Exclusions);
        vm.ExclusionSearchText = "";
        Assert.Equal(4, vm.Exclusions.Count);

        // Event kind & text filtering
        vm.SelectedEventFilter = DefenderEventKind.CfaBlock;
        var cfaEvt = Assert.Single(vm.Events);
        Assert.Equal(1123, cfaEvt.EventId);
        vm.SelectedEventFilter = null;
        vm.EventSearchText = "winword";
        var asrEvt = Assert.Single(vm.Events);
        Assert.Equal(1121, asrEvt.EventId);
    }

    [Fact]
    public void RuntimeCatalog_LoadsAllKnownRuntimes_AndIsOfflineByDefault()
    {
        var fakeWinGet = new FakeWinGetService();
        var vm = new RuntimeCatalogViewModel(winGetService: fakeWinGet);

        var expected = RuntimeDependencyCatalog.GetAllKnownRuntimes();
        Assert.Equal(expected.Count, vm.Runtimes.Count);
        Assert.All(expected, rec => Assert.Contains(vm.Runtimes, r => r.Id == rec.Id && r.WingetPackageId == rec.WingetPackageId));

        // Zero network/winget calls on construction.
        Assert.Equal(0, fakeWinGet.AvailabilityCalls);
        Assert.Equal(0, fakeWinGet.CheckCalls);
        Assert.Equal(0, fakeWinGet.UpgradeCalls);
        Assert.False(vm.HasCheckedUpgrades);
        Assert.Empty(vm.Upgrades);
    }

    [Fact]
    public void RuntimeCatalog_HighlightRuntimeId_SelectsAndClearsMatch()
    {
        var vm = new RuntimeCatalogViewModel();

        vm.HighlightRuntimeId(RuntimeDependencyCatalog.VcRedist2015To2022X64Id.ToUpperInvariant());
        Assert.Equal(RuntimeDependencyCatalog.VcRedist2015To2022X64Id, vm.HighlightedRuntimeId);
        Assert.NotNull(vm.SelectedRuntime);
        Assert.Equal(RuntimeDependencyCatalog.VcRedist2015To2022X64Id, vm.SelectedRuntime.Id);
        Assert.Single(vm.Runtimes, r => r.IsHighlighted);

        vm.HighlightRuntimeId("does-not-exist");
        Assert.Null(vm.HighlightedRuntimeId);
        Assert.Null(vm.SelectedRuntime);
        Assert.DoesNotContain(vm.Runtimes, r => r.IsHighlighted);
    }

    [Fact]
    public async Task RuntimeCatalog_InstallAndUpgrade_RouteStrictlyThroughDelegate()
    {
        var fakeWinGet = new FakeWinGetService
        {
            CheckResult = new WinGetCheckResult(
                Succeeded: true,
                Items: [new WinGetUpgradeItem("Git", "Git.Git", "2.44.0", "2.45.0", "winget")],
                ExitCode: 0,
                Error: ""),
        };

        var requests = new List<RuntimeWinGetCommand>();
        var vm = new RuntimeCatalogViewModel(
            requestWinGetAction: (cmd, _) => requests.Add(cmd),
            winGetService: fakeWinGet);

        // Install runtime routes through delegate, never calling UpgradePackageAsync.
        var runtime = vm.Runtimes.First(r => r.Id == RuntimeDependencyCatalog.DirectXJune2010Id);
        vm.InstallRuntimeCommand.Execute(runtime);
        var installReq = Assert.Single(requests);
        Assert.False(installReq.IsUpgrade);
        Assert.Equal("Microsoft.DirectX", installReq.PackageId);
        Assert.Equal(runtime.DisplayName, installReq.DisplayName);

        // Check upgrades only on explicit command.
        await vm.CheckUpgradesCommand.ExecuteAsync(null);
        Assert.Equal(1, fakeWinGet.CheckCalls);
        var upgradeRow = Assert.Single(vm.Upgrades);

        // Upgrade routes through delegate, never calling UpgradePackageAsync.
        vm.UpgradePackageCommand.Execute(upgradeRow);
        Assert.Equal(2, requests.Count);
        Assert.True(requests[1].IsUpgrade);
        Assert.Equal("Git.Git", requests[1].PackageId);
        Assert.Equal("Git", requests[1].DisplayName);
        Assert.Equal(0, fakeWinGet.UpgradeCalls);
    }

    [Fact]
    public void RuntimeCatalog_CopyWingetCommand_HasNoSilentAgreementFlagsAndRejectsBadIds()
    {
        var copied = new List<string>();
        var vm = new RuntimeCatalogViewModel(copyText: copied.Add);

        var runtime = vm.Runtimes.First(r => r.Id == RuntimeDependencyCatalog.EdgeWebView2Id);
        vm.CopyWingetCommand.Execute(runtime);
        Assert.Equal("winget install --id Microsoft.EdgeWebView2Runtime -e", copied[^1]);
        Assert.DoesNotContain("--accept-package-agreements", copied[^1], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--accept-source-agreements", copied[^1], StringComparison.OrdinalIgnoreCase);

        var upgrade = new WinGetUpgradeRow("7-Zip", "7zip.7zip", "23.0", "24.0", "winget", RuntimeCatalogViewModel.BuildSafeWingetCommand(true, "7zip.7zip"), true);
        vm.CopyWingetCommand.Execute(upgrade);
        Assert.Equal("winget upgrade --id 7zip.7zip -e", copied[^1]);
        Assert.DoesNotContain("--accept-package-agreements", copied[^1], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--accept-source-agreements", copied[^1], StringComparison.OrdinalIgnoreCase);

        Assert.Null(RuntimeCatalogViewModel.BuildSafeWingetCommand(false, "bad;calc.exe"));
        Assert.Null(RuntimeCatalogViewModel.BuildSafeWingetCommand(true, "--accept-package-agreements"));
    }

    [Fact]
    public void RuntimeCatalog_OfficialUrlGuard_AllowsOnlyCatalogHttpsUrls()
    {
        var opened = new List<string>();
        var vm = new RuntimeCatalogViewModel(openOfficialUrl: opened.Add);

        var runtime = vm.Runtimes.First(r => r.Id == RuntimeDependencyCatalog.VcRedist2015To2022X64Id);
        vm.OpenOfficialDownloadCommand.Execute(runtime);
        Assert.Equal(runtime.OfficialDownloadUrl, Assert.Single(opened));

        // Reject HTTP, non-catalog HTTPS, userinfo, and tampered row URLs.
        Assert.False(vm.TryOpenOfficialUrl("http://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist"));
        Assert.False(vm.TryOpenOfficialUrl("https://evil.example.com/vc_redist.x64.exe"));
        Assert.False(vm.TryOpenOfficialUrl("https://user:pass@learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist"));
        Assert.False(vm.TryOpenOfficialUrl(null));

        var tampered = runtime with { OfficialDownloadUrl = "https://evil.example.com/dll.zip" };
        vm.OpenOfficialDownloadCommand.Execute(tampered);

        Assert.Single(opened);
    }
}
