using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Hardening;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Popups;
using OpenPCManager.Core.Recovery;
using OpenPCManager.Core.Scan;
using System.Diagnostics;
using OpenPCManager.Core.Diagnostics;
using OpenPCManager.Core.Repair;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Services;
using OpenPCManager.Core.Space;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.SystemClean;
using OpenPCManager.Core.Theming;
using OpenPCManager.Core.Tidy;
using OpenPCManager.Core.Tools;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Core.Updates;
using OpenPCManager.Windows;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

public enum Page { Home, Security, Popups, CleanupHub, Cleanup, Space, SystemClean, TidyTools, Plans, Report, Wizard, Boost, Startup, Uninstall, Network, Hardware, More, Leftovers, ContextMenu, Services, Toolbox, Diagnostics, DevEnv, History, Settings }

public sealed partial class NavItem(Page page, SymbolRegular icon, object picture, string title, string status) : ObservableObject
{
    public Page Page { get; } = page;
    public SymbolRegular Icon { get; } = icon;
    public object Picture { get; } = picture;

    /// <summary>The icon as drawn on the classic header, where flat glyphs need the banner's ink.</summary>
    public object HeaderPicture { get; } = Art.OnHeader(picture);
    public string Title { get; } = title;
    [ObservableProperty]
    public partial string Status { get; set; } = status;
    public string AutomationId { get; } = $"Nav_{page}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public override string ToString() => Title;
}

public sealed record IssueRow(string Text, string Deduction, string ActionText, Page Target, object Picture)
{
    public override string ToString() => Text;
}

public sealed record Choice<T>(T Value, string Label)
{
    // UI Automation and screen readers use this as the list item's name.
    public override string ToString() => Label;
}

public sealed record ThemeStyleOption(
    string Id,
    string Name,
    string Description,
    System.Windows.Media.Brush PreviewBrush,
    System.Windows.Media.Brush PrimaryBrush,
    System.Windows.Media.Brush SecondaryBrush,
    System.Windows.Media.Brush SurfaceBrush,
    bool IsSelected,
    string AutomationId);

public sealed record OpenSourceCredit(
    string Name,
    string License,
    string Role,
    string Url);

/// <summary>Shared by both interfaces; neither has its own data or rules.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly Action _rebuild;
    private readonly ISystemMeter _meter;
    private readonly Action<string>? _openOfficialUrl;
    public bool IsRealHome { get; }

    public MainViewModel(
        HealthSnapshot snapshot, AppSettings settings, Action rebuild, Page start, ISecurityReader security, ISystemMeter meter,
        ScanSession session, Func<string, PlanFileResult>? openPlan = null,
        Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>? executeClean = null,
        OperationJournal? journal = null, QuarantineStore? quarantine = null,
        Risk maxExecutableRisk = Risk.Review, bool isTestRoot = true,
        IProcessReader? processReader = null,
        Func<ApprovedProcessClose, IReadOnlyList<BackgroundAppGroup>, CancellationToken, IProgress<(int, int, string)>, ProcessCloseSummary>? executeProcessClose = null,
        Func<int, IReadOnlySet<int>>? processAncestors = null,
        IStartupReader? startupReader = null,
        Func<ApprovedStartupChange, CancellationToken, StartupChangeSummary>? executeStartup = null,
        AppRuntimeEnvironment? runtimeEnv = null,
        Func<DefenderPuaBackupRecord?>? readPuaBackup = null,
        Func<ApprovedHelperAction, ProtectionMode, CancellationToken, HelperResponse>? executePua = null,
        Func<ApprovedHelperAction, StartupEntry, CancellationToken, HelperResponse>? executeMachineStartup = null,
        Func<string, StartupBackupRecord?>? readStartupBackup = null,
        IInstalledAppReader? installedAppReader = null,
        Func<ApprovedUninstall, CancellationToken, UninstallResult>? executeUninstall = null,
        ILeftoverReader? leftoverReader = null,
        Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? executeLeftoverRemove = null,
        Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? executeLeftoverRestore = null,
        Func<IReadOnlyList<LeftoverBackupRecord>>? loadLeftoverBackups = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeMachineLeftover = null,
        Func<IReadOnlyList<LeftoverBackupRecord>>? loadAdminLeftoverBackups = null,
        SpaceSession? spaceSession = null,
        IReadOnlyList<SpaceRootOption>? spaceRoots = null,
        Func<string?>? pickSpaceFolder = null,
        Action<string>? revealFolder = null,
        PopupEngine? popupEngine = null,
        IPopupMonitor? popupMonitor = null,
        Action<bool>? onTrayVisibilityChanged = null,
        Action? saveSettingsNow = null,
        Action<bool>? onDesktopMonitorChanged = null,
        IDefenderScanner? defenderScanner = null,
        Func<string?>? pickScanFolder = null,
        IHardeningReader? hardeningReader = null,
        Func<ApprovedHardeningChange, HardeningChangeResult>? executeUserHardening = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeMachineHardening = null,
        Func<string, bool>? hasUserHardeningBackup = null,
        Func<string, bool>? hasMachineHardeningBackup = null,
        IContextMenuReader? contextMenuReader = null,
        Func<ApprovedContextMenuChange, ContextMenuChangeResult>? executeUserContextMenu = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeMachineContextMenu = null,
        Func<string, bool>? hasUserContextMenuBackup = null,
        Func<string, bool>? hasMachineContextMenuBackup = null,
        UninstallDiffEngine? uninstallDiffEngine = null,
        Func<HashSet<string>>? listUserContextMenuBackups = null,
        Func<HashSet<string>>? listMachineContextMenuBackups = null,
        LargeFileSession? largeFileSession = null,
        Func<ApprovedUserFileRecycle, CancellationToken, IProgress<(int, int, string)>, UserFileRecycleSummary>? executeUserFileRecycle = null,
        Action<string>? revealFile = null,
        DuplicateFileSession? duplicateFileSession = null,
        Func<ActiveRuleSet>? getActiveRules = null,
        Func<string?>? pickRulePackFile = null,
        Func<string, (RulePackStatus Status, ActiveRuleSet Active)>? importRulePack = null,
        Func<bool, CancellationToken, Task<(RulePackStatus Status, ActiveRuleSet Active)>>? checkRuleUpdatesAsync = null,
        Func<(RulePackStatus Status, ActiveRuleSet Active)>? resetRulePack = null,
        string? initialRulePackMessage = null,
        INetworkDiagnosticsReader? networkReader = null,
        Func<ApprovedNetworkFix, NetworkFixResult>? executeNetworkFix = null,
        Func<bool>? hasUserProxyBackup = null,
        Action? openHostsFolder = null,
        IHardwareReader? hardwareReader = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeStorageReliability = null,
        ISystemCacheReader? systemCacheReader = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeSystemCacheClean = null,
        TidyScanner? tidyScanner = null,
        IFileReader? tidyFileReader = null,
        Func<ApprovedTidyRecycle, CancellationToken, IProgress<(int, int, string)>, TidyRecycleSummary>? executeTidyRecycle = null,
        IReadOnlyList<string>? defaultShortcutRoots = null,
        Func<string?>? pickTidyFolder = null,
        string? defaultEmptyDirRoot = null,
        IThirdPartyServiceManager? thirdPartyServiceManager = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeThirdPartyService = null,
        IExtendedSystemEstimator? extendedSystemEstimator = null,
        HardwareHistoryStore? hardwareHistoryStore = null,
        IFirewallReadOnlyReader? firewallReader = null,
        IDefenderAdvancedReader? defenderAdvancedReader = null,
        IContextMenuExtendedManager? contextMenuExtendedManager = null,
        Func<CancellationToken, Task<(PickedWindowInfo? Info, WindowPickerDecision? Decision)>>? pickWindowAfterDelay = null,
        IZombieUninstallerDetector? zombieDetector = null,
        IWinGetService? winGetService = null,
        IDefenderEventLogReader? defenderEventLogReader = null,
        IPersistenceAuditor? persistenceAuditor = null,
        IPowerDiagReader? powerDiagReader = null,
        IWifiTracerouteReader? wifiReader = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeRepairAction = null,
        IPeDependencyAnalyzer? peAnalyzer = null,
        IPeSignatureInspector? peSignatureInspector = null,
        IFileLockFinder? fileLockFinder = null,
        IFileHashVerifier? fileHashVerifier = null,
        IHashReputationClient? hashReputationClient = null,
        IEnvPathManager? envPathManager = null,
        Func<string, string?>? pickFile = null,
        IEngineSetupManager? engineSetupManager = null,
        IMultiEngineOrchestrator? multiEngineOrchestrator = null,
        IAppUpdateChecker? appUpdateChecker = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeDefenderPolicy = null,
        IProcessDetailInspector? processDetailInspector = null,
        ISimilarImageScanner? similarImageScanner = null,
        IExtensionStatsAnalyzer? extensionStatsAnalyzer = null,
        Func<int, bool>? isCurrentUserProcess = null,
        IReadOnlySet<int>? ancestorPids = null,
        Func<int, DateTime?>? getProcessStartTimeUtc = null,
        WinGetActionEngine? winGetActionEngine = null,
        Action<string>? copyText = null,
        Action<string>? openOfficialUrl = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeMachineEnvPath = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeHosts = null,
        UserEnvPathEngine? userEnvPathEngine = null,
        Func<IReadOnlyList<EnvPathBackupRecord>>? loadMachineEnvBackups = null,
        IHostsEditorManager? hostsEditorManager = null,
        IHashReputationConfigStore? hashReputationStore = null,
        Func<IHashReputationConfigStore, IHashReputationClient>? refreshHashReputationClient = null,
        SpaceSnapshotStore? spaceSnapshotStore = null,
        IDevEnvInspector? devEnvInspector = null,
        BootHistorySession? bootHistorySession = null,
        AppStorageSession? appStorageSession = null,
        Func<string, bool>? validateAppStorageRevealPath = null,
        Action<DesktopMonitorMode>? onDesktopMonitorModeChanged = null)
    {
        var env = runtimeEnv ?? new AppRuntimeEnvironment(false, false, null);
        IsElevated = env.IsElevated;
        IsInstalledBuild = env.IsInstalledBuild;
        IsPackagedMsix = env.IsPackagedMsix;
        _uiContext = SynchronizationContext.Current;
        _popupEngine = popupEngine;
        _onTrayVisibilityChanged = onTrayVisibilityChanged;
        _saveSettingsNow = saveSettingsNow;
        _onDesktopMonitorChanged = onDesktopMonitorChanged;
        _onDesktopMonitorModeChanged = onDesktopMonitorModeChanged;
        _getActiveRules = getActiveRules;
        _pickRulePackFile = pickRulePackFile;
        _importRulePack = importRulePack;
        _checkRuleUpdatesAsync = checkRuleUpdatesAsync;
        _resetRulePack = resetRulePack;
        _appUpdateChecker = appUpdateChecker;
        _openOfficialUrl = openOfficialUrl;
        RulePackMessage = initialRulePackMessage ?? "";
        Scan = new(session);
        Snapshot = snapshot;
        _settings = settings;
        _rebuild = rebuild;
        _meter = meter;
        IsRealHome = !isTestRoot && (processReader is not null || startupReader is not null || installedAppReader is not null || leftoverReader is not null);
        Overlay = new(executeClean, OnRealCleanFinished, maxExecutableRisk, isTestRoot);
        _spaceSession = spaceSession;
        _largeFileSession = largeFileSession;
        _duplicateFileSession = duplicateFileSession;
        _appStorageSession = appStorageSession;

        _createCockpit = () => new CockpitViewModel(
            security, meter, Overlay, readPuaBackup, executePua, env.IsInstalledBuild,
            defenderScanner, pickScanFolder, hardeningReader, executeUserHardening, executeMachineHardening,
            hasUserHardeningBackup, hasMachineHardeningBackup, defenderAdvancedReader,
            defenderEventLogReader, persistenceAuditor,
            engineSetupManager, multiEngineOrchestrator, pickFile, settings, saveSettingsNow,
            executeDefenderPolicy);
        _createContextMenu = () => new ContextMenuViewModel(
            Overlay, contextMenuReader, executeUserContextMenu, executeMachineContextMenu,
            hasUserContextMenuBackup, hasMachineContextMenuBackup, env.IsInstalledBuild,
            listUserContextMenuBackups, listMachineContextMenuBackups, contextMenuExtendedManager);
        _createServices = () => new ServicesViewModel(
            Overlay, thirdPartyServiceManager, executeThirdPartyService, env.IsInstalledBuild, () => Navigate(Page.More));
        _createToolbox = () => new ToolboxViewModel(
            Overlay, executeRepairAction, env.IsInstalledBuild,
            peAnalyzer, peSignatureInspector, fileLockFinder, fileHashVerifier, hashReputationClient, envPathManager,
            pickFile, () => Navigate(Page.More),
            openOfficialRuntimes: runtimeId => { Uninstall?.OpenOfficialRuntimes(runtimeId); Navigate(Page.Uninstall); },
            executeMachineEnvPath: executeMachineEnvPath,
            executeHosts: executeHosts,
            userEnvPathEngine: userEnvPathEngine,
            hostsEditorManager: hostsEditorManager,
            hashReputationStore: hashReputationStore,
            createHashReputationClient: refreshHashReputationClient,
            loadMachineEnvBackups: loadMachineEnvBackups);
        Overlay.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OverlayViewModel.IsRunning))
            {
                SwitchShellCommand.NotifyCanExecuteChanged();
            }
        };

        _cleanupHubModule = new(Page.CleanupHub, SymbolRegular.Broom24, Art.Clean, Loc.Get("Nav_Cleanup"), Loc.Format("Status_Cleanup", Gb(snapshot.CleanableGb)));
        _boostModule = new(Page.Boost, SymbolRegular.Rocket24, Art.Boost, Loc.Get("Nav_Boost"), Loc.Format("Status_Boost", snapshot.BackgroundApps, Gb(snapshot.BackgroundMemoryGb)));
        _startupModule = new(Page.Startup, SymbolRegular.Power24, Art.Startup, Loc.Get("Nav_Startup"), Loc.Format("Status_Startup", snapshot.StartupEnabled, snapshot.StartupSuggested));
        _uninstallModule = new(Page.Uninstall, SymbolRegular.AppsList24, Art.Uninstall, Loc.Get("Nav_Uninstall"), Loc.Format("Status_Uninstall", snapshot.InstalledApps));
        _networkModule = new(Page.Network, SymbolRegular.Globe24, Art.Web, Loc.Get("Nav_Network"), Loc.Get("Status_NetworkOffline"));
        _hardwareModule = new(Page.Hardware, SymbolRegular.DeveloperBoard24, Art.Hardware, Loc.Get("Nav_Hardware"), Loc.Get("Status_HardwareReady"));
        Modules =
        [
            _cleanupHubModule,
            _boostModule,
            _startupModule,
            _uninstallModule,
            _networkModule,
            _hardwareModule,
        ];
        Home = new(Page.Home, SymbolRegular.Home24, Art.Check, Loc.Get("Nav_Home"), "");
        CheckTab = new(Page.Home, SymbolRegular.Stethoscope24, Art.Check, Loc.Get("Nav_Check"), "");
        Security = new(Page.Security, SymbolRegular.ShieldCheckmark24, Art.Security, Loc.Get("Nav_Security"), "");
        MoreItem = new(Page.More, SymbolRegular.Apps24, Art.Leftovers, Loc.Get("Nav_More"), "");
        PopupsItem = new(Page.Popups, SymbolRegular.Window24, Art.Security, Loc.Get("Nav_Popups"), "");
        ContextMenuItem = new(Page.ContextMenu, SymbolRegular.PanelRight24, Art.Leftovers, Loc.Get("Nav_ContextMenu"), "");
        HistoryItem = new(Page.History, SymbolRegular.History24, Art.History, Loc.Get("Nav_History"), "");
        SettingsItem = new(Page.Settings, SymbolRegular.Settings24, Art.Settings, Loc.Get("Nav_Settings"), "");

        ClassicTabs = [CheckTab, Security, .. Modules, MoreItem, SettingsItem];
        Issues = snapshot.Issues.Select(ToRow).ToList();
        Boost = new(Overlay, processReader, executeProcessClose, Environment.ProcessId, processAncestors, processDetailInspector);
        Startup = new(Overlay, startupReader, executeStartup, executeMachineStartup, readStartupBackup, bootHistorySession);
        Leftovers = new(Overlay, leftoverReader, executeLeftoverRemove, executeLeftoverRestore, loadLeftoverBackups, executeMachineLeftover, loadAdminLeftoverBackups);
        Action<RuntimeWinGetCommand, Action>? dispatchWinGet = winGetActionEngine is null
            ? null
            : (cmd, onDone) => Overlay.RequestWinGetAction(
                new WinGetActionRequest(cmd.IsUpgrade ? WinGetActionKind.Upgrade : WinGetActionKind.Install, cmd.PackageId, cmd.DisplayName),
                winGetActionEngine.ExecuteAsync,
                onFinished: onDone);
        Uninstall = new(
            Overlay, env.IsElevated, installedAppReader, executeUninstall,
            () => { Leftovers.Load(); Navigate(Page.Leftovers); },
            uninstallDiffEngine, executeLeftoverRemove, revealFolder,
            () => { ContextMenu.Load(); Navigate(Page.ContextMenu); },
            () => { Startup.Load(); Navigate(Page.Startup); },
            () => { Leftovers.Load(); if (IsRealHome) RefreshHealth(); },
            loadIcon: null,
            zombieDetector: zombieDetector,
            winGetService: winGetService,
            requestWinGetAction: dispatchWinGet,
            copyText: copyText,
            openOfficialUrl: openOfficialUrl,
            winGetIgnoreStore: isTestRoot ? null : new WinGetIgnoreStore(WinGetIgnoreStore.DefaultPath),
            isAppRunning: isTestRoot ? null : IsWinGetAppRunning);

        _createSpace = () =>
        {
            LargeFilesViewModel? largeFilesVm = null;
            if (largeFileSession is not null)
            {
                largeFilesVm = new LargeFilesViewModel(
                    largeFileSession,
                    Overlay,
                    () => _space?.SelectedRoot?.Path,
                    executeUserFileRecycle,
                    revealFile,
                    OnRealCleanFinished);
            }

            DuplicateFilesViewModel? duplicatesVm = null;
            if (duplicateFileSession is not null)
            {
                duplicatesVm = new DuplicateFilesViewModel(
                    duplicateFileSession,
                    Overlay,
                    () => _space?.SelectedRoot?.Path,
                    executeUserFileRecycle,
                    revealFile,
                    OnRealCleanFinished);
            }

            SimilarImagesViewModel? similarImagesVm = null;
            if (similarImageScanner is not null)
            {
                similarImagesVm = new SimilarImagesViewModel(
                    Overlay,
                    () => _space?.SelectedRoot?.Path,
                    similarImageScanner,
                    executeUserFileRecycle,
                    revealFile,
                    OnRealCleanFinished);
            }

            AppStorageViewModel? appStorageVm = appStorageSession is null
                ? null
                : new AppStorageViewModel(
                    appStorageSession,
                    () => Navigate(Page.Cleanup),
                    () => Navigate(Page.Uninstall),
                    revealFolder,
                    validateAppStorageRevealPath);

            return new SpaceViewModel(
                spaceSession ?? new SpaceSession((_, _, _) => throw new InvalidOperationException("Space scanner not configured.")),
                spaceRoots ?? [],
                () => Navigate(Page.Cleanup),
                pickSpaceFolder,
                revealFolder,
                largeFilesVm,
                duplicatesVm,
                similarImagesVm,
                extensionStatsAnalyzer,
                spaceSnapshotStore,
                appStorageVm);
        };

        Popups = new(
            Overlay,
            popupEngine,
            popupMonitor,
            () => _settings.PopupMonitorEnabled,
            value => { _settings.PopupMonitorEnabled = value; _saveSettingsNow?.Invoke(); },
            () => _settings.PopupBlockingEnabled,
            value => { _settings.PopupBlockingEnabled = value; _saveSettingsNow?.Invoke(); },
            pickWindowAfterDelay);

        _createNetwork = () => new NetworkViewModel(
            Overlay, networkReader, executeNetworkFix, hasUserProxyBackup, openHostsFolder, _meter, firewallReader, wifiReader,
            executeProcessClose, isCurrentUserProcess, ancestorPids, Environment.ProcessId, getProcessStartTimeUtc);
        _createHardware = () => new HardwareViewModel(
            Overlay, hardwareReader, executeStorageReliability, env.IsInstalledBuild, _meter, hardwareHistoryStore, powerDiagReader);
        _createSystemClean = () => new SystemCleanViewModel(
            Overlay, systemCacheReader, executeSystemCacheClean, env.IsInstalledBuild, () => Navigate(Page.CleanupHub), extendedSystemEstimator);
        _createTidy = () => new TidyViewModel(
            Overlay, tidyScanner, tidyFileReader, executeTidyRecycle, pickTidyFolder, defaultShortcutRoots, () => Navigate(Page.CleanupHub), revealFolder, defaultEmptyDirRoot);
        _createHistory = () => new HistoryViewModel(
            Overlay,
            journal,
            quarantine,
            loadRecoveryItems: () => BuildRecoveryCenterItems(
                journal, quarantine, envPathManager, userEnvPathEngine, loadMachineEnvBackups,
                hostsEditorManager, hasUserProxyBackup, loadLeftoverBackups, loadAdminLeftoverBackups,
                listUserContextMenuBackups, listMachineContextMenuBackups, env.IsInstalledBuild,
                executeMachineEnvPath is not null, executeHosts is not null, executeNetworkFix is not null),
            invokeRecoveryAction: item => InvokeRecoveryCenterItem(
                item, quarantine, userEnvPathEngine, executeMachineEnvPath, executeHosts, executeNetworkFix));

        var memExcludedRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ruleExclusionStore = isTestRoot ? null : new CleanupExclusionStore(CleanupExclusionStore.DefaultPath);
        _createWorkbench = () => new WorkbenchViewModel(
            Overlay,
            session,
            excludeRule: (ruleId, note) =>
            {
                if (string.IsNullOrWhiteSpace(ruleId))
                {
                    return false;
                }

                if (ruleExclusionStore is null)
                {
                    return memExcludedRules.Add(ruleId);
                }

                var current = ruleExclusionStore.Load().ToList();
                if (current.Any(e => e.Kind == CleanupExclusionKind.RuleId && string.Equals(e.Pattern, ruleId, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }

                current.Add(new CleanupExclusionEntry(
                    Id: Guid.NewGuid().ToString("N"),
                    Kind: CleanupExclusionKind.RuleId,
                    Pattern: ruleId,
                    Enabled: true,
                    Note: note,
                    CreatedAt: DateTimeOffset.UtcNow));
                return ruleExclusionStore.Save(current);
            },
            isRuleExcluded: ruleId =>
            {
                if (string.IsNullOrWhiteSpace(ruleId))
                {
                    return false;
                }

                if (ruleExclusionStore is null)
                {
                    return memExcludedRules.Contains(ruleId);
                }

                return ruleExclusionStore.Load().Any(e =>
                    e.Enabled && e.Kind == CleanupExclusionKind.RuleId
                    && string.Equals(e.Pattern, ruleId, StringComparison.OrdinalIgnoreCase));
            });

        _createDiagnostics = () => new DiagnosticsViewModel(
            _meter,
            () => Snapshot,
            Navigate,
            getStartupStats: () => (Startup.Suggested.Count + Startup.Keep.Count + Startup.MachineItems.Count, Startup.Suggested.Count),
            getBoostStats: () => (Boost.Rows.Count, Boost.Rows.Sum(r => r.Group?.TotalWorkingSetBytes ?? 0L)),
            getSecuritySummary: () => _cockpit?.Summary ?? "",
            getNetworkSummary: () => _network is null ? "" : (string.IsNullOrWhiteSpace(_network.HeroSubtitle) ? _network.HeroTitle : $"{_network.HeroTitle} · {_network.HeroSubtitle}"),
            getHardwareSummary: () => _hardware is null ? "" : (string.IsNullOrWhiteSpace(_hardware.HeroSubtitle) ? _hardware.HeroTitle : $"{_hardware.HeroTitle} · {_hardware.HeroSubtitle}"),
            pickExportPath: (filter, defaultName) =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog { Filter = filter, FileName = defaultName };
                return dlg.ShowDialog() == true ? dlg.FileName : null;
            },
            getBootSummary: Startup.BootTrend is null ? null : Startup.BootTrend.GetDiagnosticSummary,
            getAppStorageSummary: _space?.AppStorage is null ? null : _space.AppStorage.GetDiagnosticSummary);

        _createDevEnv = () => new DevEnvViewModel(devEnvInspector, revealFolder, copyText, () => Navigate(Page.Cleanup));
        _createPlans = () =>
        {
            var plans = new PlansViewModel(Overlay, openPlan);
            if (session.Snapshot is { } snap)
            {
                plans.Load(snap);
            }

            return plans;
        };
        _createReport = () => new ReportViewModel(Overlay, session);
        _createWizard = () => isTestRoot ? new WizardViewModel() : new WizardViewModel(session, executeClean, maxExecutableRisk, startupReader, executeStartup);

        Palette = new(NavigateFromPalette, PlanFor, () => session.Snapshot);

        _loaded = session.Snapshot;
        if (IsRealHome)
        {
            RefreshHealth();
        }

        session.Changed += OnScanChanged;
        if (_spaceSession is not null)
        {
            _spaceSession.Changed += OnSpaceChanged;
        }
        if (_largeFileSession is not null)
        {
            _largeFileSession.Changed += OnLargeFilesChanged;
        }
        if (_duplicateFileSession is not null)
        {
            _duplicateFileSession.Changed += OnDuplicatesChanged;
        }
        if (_appStorageSession is not null)
        {
            _appStorageSession.Changed += OnAppStorageChanged;
        }
        if (_popupEngine is not null)
        {
            _popupEngine.Changed += OnPopupsChanged;
        }
        Navigate(start);
    }

    private readonly SynchronizationContext? _uiContext;
    private readonly PopupEngine? _popupEngine;
    private readonly Action<bool>? _onTrayVisibilityChanged;
    private readonly Action? _saveSettingsNow;
    private readonly Action<bool>? _onDesktopMonitorChanged;
    private readonly Func<ActiveRuleSet>? _getActiveRules;
    private readonly Func<string?>? _pickRulePackFile;
    private readonly Func<string, (RulePackStatus Status, ActiveRuleSet Active)>? _importRulePack;
    private readonly Func<bool, CancellationToken, Task<(RulePackStatus Status, ActiveRuleSet Active)>>? _checkRuleUpdatesAsync;
    private readonly IAppUpdateChecker? _appUpdateChecker;
    private readonly Func<(RulePackStatus Status, ActiveRuleSet Active)>? _resetRulePack;
    private readonly NavItem _cleanupHubModule;
    private readonly NavItem _boostModule;
    private readonly NavItem _startupModule;
    private readonly NavItem _uninstallModule;
    private readonly NavItem _networkModule;
    private readonly NavItem _hardwareModule;

    private ScanSnapshot? _loaded;

    private readonly Action<DesktopMonitorMode>? _onDesktopMonitorModeChanged;
    private readonly SpaceSession? _spaceSession;
    private readonly LargeFileSession? _largeFileSession;
    private readonly DuplicateFileSession? _duplicateFileSession;
    private readonly AppStorageSession? _appStorageSession;
    private readonly Func<CockpitViewModel> _createCockpit;
    private readonly Func<SpaceViewModel> _createSpace;
    private readonly Func<NetworkViewModel> _createNetwork;
    private readonly Func<HardwareViewModel> _createHardware;
    private readonly Func<SystemCleanViewModel> _createSystemClean;
    private readonly Func<TidyViewModel> _createTidy;
    private readonly Func<ContextMenuViewModel> _createContextMenu;
    private readonly Func<ServicesViewModel> _createServices;
    private readonly Func<ToolboxViewModel> _createToolbox;
    private readonly Func<DiagnosticsViewModel> _createDiagnostics;
    private readonly Func<DevEnvViewModel> _createDevEnv;
    private readonly Func<HistoryViewModel> _createHistory;
    private readonly Func<WorkbenchViewModel> _createWorkbench;
    private readonly Func<PlansViewModel> _createPlans;
    private readonly Func<ReportViewModel> _createReport;
    private readonly Func<WizardViewModel> _createWizard;

    private CockpitViewModel? _cockpit;
    private SpaceViewModel? _space;
    private NetworkViewModel? _network;
    private HardwareViewModel? _hardware;
    private SystemCleanViewModel? _systemClean;
    private TidyViewModel? _tidy;
    private ContextMenuViewModel? _contextMenu;
    private ServicesViewModel? _services;
    private ToolboxViewModel? _toolbox;
    private DiagnosticsViewModel? _diagnostics;
    private DevEnvViewModel? _devEnv;
    private HistoryViewModel? _history;
    private WorkbenchViewModel? _workbench;
    private PlansViewModel? _plans;
    private ReportViewModel? _report;
    private WizardViewModel? _wizard;

    public ScanViewModel Scan { get; }
    public SpaceViewModel Space => _space ??= _createSpace();
    public NetworkViewModel Network => _network ??= _createNetwork();
    public HardwareViewModel Hardware => _hardware ??= _createHardware();
    public SystemCleanViewModel SystemClean => _systemClean ??= _createSystemClean();
    public TidyViewModel Tidy => _tidy ??= _createTidy();
    public PopupsViewModel Popups { get; }
    public ContextMenuViewModel ContextMenu => _contextMenu ??= _createContextMenu();
    public ServicesViewModel Services => _services ??= _createServices();
    public ToolboxViewModel Toolbox => _toolbox ??= _createToolbox();
    public DiagnosticsViewModel Diagnostics => _diagnostics ??= _createDiagnostics();
    public DevEnvViewModel DevEnv => _devEnv ??= _createDevEnv();
    public TaskCenterViewModel TaskCenter { get; } = new();

    internal bool IsViewModelMaterialized(string name) => name switch
    {
        nameof(Cockpit) => _cockpit is not null,
        nameof(Space) => _space is not null,
        nameof(Network) => _network is not null,
        nameof(Hardware) => _hardware is not null,
        nameof(SystemClean) => _systemClean is not null,
        nameof(Tidy) => _tidy is not null,
        nameof(ContextMenu) => _contextMenu is not null,
        nameof(Services) => _services is not null,
        nameof(Toolbox) => _toolbox is not null,
        nameof(Diagnostics) => _diagnostics is not null,
        nameof(DevEnv) => _devEnv is not null,
        nameof(History) => _history is not null,
        nameof(Workbench) => _workbench is not null,
        nameof(Plans) => _plans is not null,
        nameof(Report) => _report is not null,
        nameof(Wizard) => _wizard is not null,
        _ => false,
    };

    /// <summary>Stops listening to background sessions, which outlive this window.</summary>
    public void Detach()
    {
        _cockpit?.CancelPendingOperations();
        if (_space?.SimilarImages is { IsScanning: true } similar)
        {
            similar.CancelCommand.Execute(null);
        }

        Scan.Session.Changed -= OnScanChanged;
        if (_spaceSession is not null)
        {
            _spaceSession.Changed -= OnSpaceChanged;
        }
        if (_largeFileSession is not null)
        {
            _largeFileSession.Changed -= OnLargeFilesChanged;
        }
        if (_duplicateFileSession is not null)
        {
            _duplicateFileSession.Changed -= OnDuplicatesChanged;
        }
        if (_appStorageSession is not null)
        {
            _space?.AppStorage?.Detach();
            _appStorageSession.Changed -= OnAppStorageChanged;
        }
        Startup.BootTrend?.Detach();
        if (_popupEngine is not null)
        {
            _popupEngine.Changed -= OnPopupsChanged;
        }
    }

    private void OnPopupsChanged()
    {
        if (_uiContext is not null)
        {
            _uiContext.Post(_ => { Loc.Use(); Popups.Refresh(); }, null);
        }
        else
        {
            Popups.Refresh();
        }
    }

    private void OnSpaceChanged()
    {
        if (_spaceSession is null)
        {
            return;
        }

        if (_spaceSession.Phase == SpacePhase.Scanning)
        {
            TaskCenter.ReportRunning(
                "space",
                Loc.Get("TaskCenter_SpaceTitle"),
                Loc.Format("Space_Progress", _spaceSession.Progress.FoldersScanned, _spaceSession.Progress.FilesScanned, Text.Size(_spaceSession.Progress.TotalBytes)),
                _spaceSession.Cancel);
            if (!IsSpace)
            {
                return;
            }
        }
        else if (_spaceSession.Phase == SpacePhase.Done)
        {
            TaskCenter.ReportCompleted("space", Loc.Get("TaskCenter_SpaceTitle"), Loc.Get("TaskCenter_Done"));
        }

        if (_space is null)
        {
            return;
        }

        Loc.Use();
        _space.Refresh();
    }

    private void OnAppStorageChanged()
    {
        if (_appStorageSession is null)
        {
            return;
        }

        if (_appStorageSession.Phase == AppStorageSessionPhase.Scanning)
        {
            var detail = _appStorageSession.TotalCount > 0
                ? Loc.Format("AppStorage_Progress", _appStorageSession.DoneCount, _appStorageSession.TotalCount, _appStorageSession.CurrentAppName)
                : Loc.Get("AppStorage_Scanning");
            TaskCenter.ReportRunning("appstorage", Loc.Get("AppStorage_TabTitle"), detail, _appStorageSession.Cancel);
        }
        else if (_appStorageSession.Phase == AppStorageSessionPhase.Complete)
        {
            TaskCenter.ReportCompleted("appstorage", Loc.Get("AppStorage_TabTitle"), Loc.Get("TaskCenter_Done"));
        }
    }

    private void OnLargeFilesChanged()
    {
        if (_space?.LargeFiles is null)
        {
            return;
        }

        if (_space.LargeFiles.Session.Phase == SpacePhase.Scanning && !IsSpace)
        {
            return;
        }

        Loc.Use();
        _space.LargeFiles.Refresh();
        _space.Refresh();
    }

    private void OnDuplicatesChanged()
    {
        if (_space?.Duplicates is null)
        {
            return;
        }

        if (_space.Duplicates.Session.Phase == SpacePhase.Scanning && !IsSpace)
        {
            return;
        }

        Loc.Use();
        _space.Duplicates.Refresh();
        _space.Refresh();
    }

    private void OnScanChanged()
    {
        if (Scan.Session.Phase == ScanPhase.Scanning)
        {
            TaskCenter.ReportRunning(
                "scan",
                Loc.Get("TaskCenter_ScanTitle"),
                $"{Scan.Session.Progress.Files:N0} files",
                Scan.Session.Cancel);
        }
        else if (Scan.Session.Phase == ScanPhase.Done)
        {
            TaskCenter.ReportCompleted("scan", Loc.Get("TaskCenter_ScanTitle"), Loc.Get("TaskCenter_Done"));
        }

        // The language may have changed since the scan was started.
        Loc.Use();
        Scan.Refresh();
        // Progress reports leave the lists alone; only a new result rebuilds them.
        if (Scan.Session.Snapshot is { } snapshot && !ReferenceEquals(snapshot, _loaded))
        {
            _loaded = snapshot;
            _workbench?.Load();
            _plans?.Load(snapshot);
            _report?.Load();
            if (IsRealHome)
            {
                RefreshHealth();
            }
        }

        OnPropertyChanged(nameof(ShowReportState));
        OnPropertyChanged(nameof(ShowReportList));
    }

    private void OnRealCleanFinished()
    {
        _history?.Load();
        if (IsRealHome)
        {
            RefreshHealth();
        }
    }

    public void RefreshHealth()
    {
        if (!IsRealHome)
        {
            return;
        }

        double diskTotalGb = 0;
        double diskFreeGb = 0;
        try
        {
            var sample = _meter.Sample();
            if (sample.DiskTotal > 0)
            {
                diskTotalGb = sample.DiskTotal / (1024d * 1024 * 1024);
                diskFreeGb = Math.Max(0, sample.DiskTotal - sample.DiskUsed) / (1024d * 1024 * 1024);
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
        }

        double cleanableGb = 0;
        double reviewGb = 0;
        if (Scan.Session.Snapshot is { } scanSnap)
        {
            const double gib = 1024d * 1024 * 1024;
            cleanableGb = scanSnap.Candidates.Where(c => c.Rule.Risk == Risk.Low).Sum(c => c.Bytes) / gib;
            reviewGb = scanSnap.Candidates.Where(c => c.Rule.Risk == Risk.Review).Sum(c => c.Bytes) / gib;
        }

        var startupEnabled = Startup.IsReal
            ? Startup.Suggested.Count + Startup.MachineItems.Count(e => e.Entry?.State == StartupEntryState.Enabled)
            : 0;
        var startupSuggested = Startup.IsReal ? Startup.Suggested.Count : 0;
        var installedApps = Uninstall.IsReal ? Uninstall.Rows.Count : 0;
        var leftovers = Leftovers.IsReal
            ? Leftovers.Rows.Count + Leftovers.MachineRows.Count + Leftovers.ReadOnlyRows.Count
            : 0;
        var bgApps = Boost.IsReal ? Boost.Rows.Count : 0;
        var bgMemGb = Boost.IsReal
            ? Boost.Rows.Sum(r => r.Group?.TotalWorkingSetBytes ?? 0) / (1024d * 1024 * 1024)
            : 0;

        Snapshot = HealthSnapshot.FromLiveData(
            diskTotalGb, diskFreeGb, cleanableGb, reviewGb,
            startupEnabled, startupSuggested, installedApps, leftovers,
            bgApps, bgMemGb, DateTimeOffset.Now);
        Issues = Snapshot.Issues.Select(ToRow).ToList();

        _cleanupHubModule.Status = Loc.Format("Status_Cleanup", Gb(Snapshot.CleanableGb));
        _boostModule.Status = Loc.Format("Status_Boost", Snapshot.BackgroundApps, Gb(Snapshot.BackgroundMemoryGb));
        _startupModule.Status = Startup.BootTrend?.LatestCompactText is { Length: > 0 } bootText
            ? Loc.Format("Status_StartupWithBoot", Snapshot.StartupEnabled, bootText)
            : Loc.Format("Status_Startup", Snapshot.StartupEnabled, Snapshot.StartupSuggested);
        _uninstallModule.Status = Loc.Format("Status_Uninstall", Snapshot.InstalledApps);

        OnPropertyChanged(nameof(Snapshot));
        OnPropertyChanged(nameof(Issues));
        OnPropertyChanged(nameof(HasIssues));
        OnPropertyChanged(nameof(HasNoIssues));
        OnPropertyChanged(nameof(DiskFree));
        OnPropertyChanged(nameof(DiskTotal));
        OnPropertyChanged(nameof(CheckedAtText));
        OnPropertyChanged(nameof(OtherWidth));
        OnPropertyChanged(nameof(ReviewWidth));
        OnPropertyChanged(nameof(CleanWidth));
        OnPropertyChanged(nameof(FreeWidth));
        OnPropertyChanged(nameof(LegendOther));
        OnPropertyChanged(nameof(LegendReview));
        OnPropertyChanged(nameof(LegendClean));
        OnPropertyChanged(nameof(LegendFree));
        OnPropertyChanged(nameof(Score));
        OnPropertyChanged(nameof(ScoreName));
        OnPropertyChanged(nameof(Weather));
        OnPropertyChanged(nameof(WeatherText));
        OnPropertyChanged(nameof(ScoreTitle));
    }

    public OverlayViewModel Overlay { get; }
    public const string OfficialWebsiteUrl = "https://openpcmanager.com";
    public const string PublisherWebsiteUrl = "https://web.casa";
    public const string GitHubRepoUrl = "https://github.com/web-casa/openPCManager";

    private static readonly HashSet<string> AllowedProjectUrls = new(StringComparer.OrdinalIgnoreCase)
    {
        OfficialWebsiteUrl,
        PublisherWebsiteUrl,
        GitHubRepoUrl,
        "https://github.com/lepoco/wpfui",
        "https://github.com/dotnet/runtime",
        "https://github.com/CommunityToolkit/dotnet",
        "https://github.com/MichaCo/DnsClient.NET",
        "https://github.com/Jinjinov/Hardware.Info",
        "https://github.com/modelcontextprotocol/csharp-sdk",
        "https://github.com/builtbybel/FluentCleaner",
        "https://github.com/MoscaDotTo/Winapp2",
    };

    public static bool IsAllowedProjectUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var normalized = uri.AbsoluteUri.TrimEnd('/');
        return AllowedProjectUrls.Contains(normalized);
    }

    public string AppVersionTag => $"v{typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.6.0"} · GPL-3.0";

    public IReadOnlyList<OpenSourceCredit> OpenSourceCredits =>
    [
        new("WPF-UI", "MIT", Loc.Get("Credit_WpfUi"), "https://github.com/lepoco/wpfui"),
        new(".NET 11 & WPF", "MIT", Loc.Get("Credit_DotNet"), "https://github.com/dotnet/runtime"),
        new("CommunityToolkit.Mvvm", "MIT", Loc.Get("Credit_Mvvm"), "https://github.com/CommunityToolkit/dotnet"),
        new("DnsClient.NET", "Apache-2.0", Loc.Get("Credit_DnsClient"), "https://github.com/MichaCo/DnsClient.NET"),
        new("Hardware.Info", "MIT", Loc.Get("Credit_HardwareInfo"), "https://github.com/Jinjinov/Hardware.Info"),
        new("ModelContextProtocol.Core", "Apache-2.0", Loc.Get("Credit_Mcp"), "https://github.com/modelcontextprotocol/csharp-sdk"),
        new("FluentCleaner", "MIT", Loc.Get("Credit_FluentCleaner"), "https://github.com/builtbybel/FluentCleaner"),
        new("Winapp2", "CC-BY-SA-4.0", Loc.Get("Credit_Winapp2"), "https://github.com/MoscaDotTo/Winapp2"),
    ];

    [RelayCommand]
    private void OpenProjectUrl(string? url)
    {
        if (IsAllowedProjectUrl(url))
        {
            _openOfficialUrl?.Invoke(url!.Trim());
        }
    }

    public bool IsElevated { get; }
    public bool IsInstalledBuild { get; }
    public bool IsPackagedMsix { get; }

    /// <summary>External GitHub Release update checker is hidden inside MS Store MSIX packages (Policy 10.2.3).</summary>
    public bool ShowOnlineUpdateSection => !IsPackagedMsix;
    public CockpitViewModel Cockpit => _cockpit ??= _createCockpit();
    public BoostViewModel Boost { get; }
    public StartupViewModel Startup { get; }
    public UninstallViewModel Uninstall { get; }
    public LeftoversViewModel Leftovers { get; }
    public HistoryViewModel History => _history ??= _createHistory();
    public WorkbenchViewModel Workbench => _workbench ??= _createWorkbench();
    public PlansViewModel Plans => _plans ??= _createPlans();
    public ReportViewModel Report => _report ??= _createReport();
    public WizardViewModel Wizard => _wizard ??= _createWizard();
    public PaletteViewModel Palette { get; }

    public bool IsClassic => SelectedShell == ShellMode.Classic;
    public double ClassicScale => _settings.LargeText ? 1.15 : 1.0;

    public bool LargeText
    {
        get => _settings.LargeText;
        set { if (value != _settings.LargeText) { _settings.LargeText = value; _rebuild(); } }
    }

    public bool Effects
    {
        get => _settings.Effects;
        set { if (value != _settings.Effects) { _settings.Effects = value; _rebuild(); } }
    }

    public bool ShowTrayIcon
    {
        get => _settings.ShowTrayIcon;
        set
        {
            if (value != _settings.ShowTrayIcon)
            {
                _settings.ShowTrayIcon = value;
                _saveSettingsNow?.Invoke();
                _onTrayVisibilityChanged?.Invoke(value);
                OnPropertyChanged();
            }
        }
    }

    public bool MinimizeToTray
    {
        get => _settings.MinimizeToTray;
        set
        {
            if (value != _settings.MinimizeToTray)
            {
                _settings.MinimizeToTray = value;
                _saveSettingsNow?.Invoke();
                OnPropertyChanged();
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransferMessage))]
    public partial string TransferMessage { get; private set; } = "";

    public bool HasTransferMessage => TransferMessage.Length > 0;

    [RelayCommand]
    private void ExportConfig()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json",
            FileName = $"openpcmanager-config-{DateTimeOffset.Now:yyyyMMdd}.json",
        };
        if (dlg.ShowDialog() != true)
        {
            return;
        }

        var exclusionStore = new CleanupExclusionStore(CleanupExclusionStore.DefaultPath);
        var exclusions = exclusionStore.Load();
        var bundle = ConfigTransferService.BuildBundle(
            _settings,
            cleanupExclusions: exclusions,
            appVersion: "0.6.0",
            userName: Environment.UserName,
            userProfilePath: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (ConfigTransferService.SaveToFileAtomic(dlg.FileName, bundle, out var err))
        {
            TransferMessage = Loc.Format("Settings_ExportOk", System.IO.Path.GetFileName(dlg.FileName));
        }
        else
        {
            TransferMessage = err ?? Loc.Get("Settings_TransferFailed");
        }
    }

    [RelayCommand]
    private void ImportConfig()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "JSON (*.json)|*.json",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var info = new System.IO.FileInfo(dlg.FileName);
            if (info.Length > 2_097_152)
            {
                TransferMessage = Loc.Get("Settings_TransferFailed");
                return;
            }

            var json = System.IO.File.ReadAllText(dlg.FileName);
            var parsed = ConfigTransferService.ParseAndValidate(json);
            if (!parsed.Succeeded || parsed.Bundle is null)
            {
                TransferMessage = parsed.Error ?? Loc.Get("Settings_TransferFailed");
                return;
            }

            var exclusionStore = new CleanupExclusionStore(CleanupExclusionStore.DefaultPath);
            var exclusions = exclusionStore.Load().ToList();
            var res = ConfigTransferService.ApplyImport(
                parsed.Bundle,
                _settings,
                targetExclusions: exclusions,
                targetUserProfilePath: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            if (res.Succeeded)
            {
                _saveSettingsNow?.Invoke();
                if (res.ImportedExclusionsCount > 0)
                {
                    exclusionStore.Save(exclusions);
                }

                _onTrayVisibilityChanged?.Invoke(_settings.ShowTrayIcon);
                _onDesktopMonitorChanged?.Invoke(_settings.DesktopMonitor.Enabled);
                var countNote = res.ImportedExclusionsCount > 0
                    ? $"{res.AppliedSettingsCount} (+{res.ImportedExclusionsCount})"
                    : res.AppliedSettingsCount.ToString();
                TransferMessage = Loc.Format("Settings_ImportOk", countNote);
                OnPropertyChanged(string.Empty);
            }
            else
            {
                TransferMessage = res.Error ?? Loc.Get("Settings_TransferFailed");
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            TransferMessage = e.Message;
        }
    }

    public void RefreshDesktopMonitorToggle()
    {
        OnPropertyChanged(nameof(DesktopMonitorEnabled));
        OnPropertyChanged(nameof(SelectedDesktopMonitorMode));
    }

    public void RefreshDesktopMonitorSettings() => RefreshDesktopMonitorToggle();

    public IReadOnlyList<Choice<DesktopMonitorMode>> DesktopMonitorModes { get; } =
    [
        new(DesktopMonitorMode.Memory, Loc.Get("DesktopMonitor_Mode_Memory")),
        new(DesktopMonitorMode.Network, Loc.Get("DesktopMonitor_Mode_Network")),
        new(DesktopMonitorMode.Game, Loc.Get("DesktopMonitor_Mode_Game")),
        new(DesktopMonitorMode.Overview, Loc.Get("DesktopMonitor_Mode_Overview")),
    ];

    public DesktopMonitorMode SelectedDesktopMonitorMode
    {
        get => _settings.DesktopMonitor.Mode;
        set
        {
            if (value != _settings.DesktopMonitor.Mode && Enum.IsDefined(value))
            {
                _settings.DesktopMonitor.Mode = value;
                _saveSettingsNow?.Invoke();
                _onDesktopMonitorModeChanged?.Invoke(value);
                OnPropertyChanged();
            }
        }
    }

    public bool BootTimeNotificationEnabled
    {
        get => _settings.BootTimeNotificationEnabled;
        set
        {
            if (value != _settings.BootTimeNotificationEnabled)
            {
                _settings.BootTimeNotificationEnabled = value;
                _saveSettingsNow?.Invoke();
                OnPropertyChanged();
            }
        }
    }

    public bool DesktopMonitorEnabled
    {
        get => _settings.DesktopMonitor.Enabled;
        set
        {
            if (value != _settings.DesktopMonitor.Enabled)
            {
                _settings.DesktopMonitor.Enabled = value;
                _saveSettingsNow?.Invoke();
                _onDesktopMonitorChanged?.Invoke(value);
                OnPropertyChanged();
            }
        }
    }

    public bool CleanupReminderEnabled
    {
        get => _settings.CleanupReminderEnabled;
        set
        {
            if (value != _settings.CleanupReminderEnabled)
            {
                _settings.CleanupReminderEnabled = value;
                _saveSettingsNow?.Invoke();
                OnPropertyChanged();
            }
        }
    }

    public IReadOnlyList<Choice<int>> ReminderThresholdChoices { get; } =
    [
        new(10, "10 GB"),
        new(20, "20 GB"),
        new(50, "50 GB"),
    ];

    public int LowDiskReminderThresholdGb
    {
        get => _settings.LowDiskReminderThresholdGb;
        set
        {
            if (value != _settings.LowDiskReminderThresholdGb)
            {
                _settings.LowDiskReminderThresholdGb = value;
                _saveSettingsNow?.Invoke();
                OnPropertyChanged();
            }
        }
    }

    public IReadOnlyList<Choice<int>> PeriodicReminderChoices { get; } =
    [
        new(0, Loc.Get("Settings_ReminderOff")),
        new(7, Loc.Format("Settings_ReminderDays", 7)),
        new(14, Loc.Format("Settings_ReminderDays", 14)),
        new(30, Loc.Format("Settings_ReminderDays", 30)),
    ];

    public int PeriodicReminderDays
    {
        get => _settings.PeriodicReminderDays;
        set
        {
            if (value != _settings.PeriodicReminderDays)
            {
                _settings.PeriodicReminderDays = value;
                _saveSettingsNow?.Invoke();
                OnPropertyChanged();
            }
        }
    }

    public bool AllowOnlineRuleCheck
    {
        get => _settings.AllowOnlineRuleCheck;
        set
        {
            if (value != _settings.AllowOnlineRuleCheck)
            {
                _settings.AllowOnlineRuleCheck = value;
                _saveSettingsNow?.Invoke();
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanCheckRuleUpdates));
                CheckRuleUpdatesCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool AllowOnlineUpdateCheck
    {
        get => _settings.AllowOnlineUpdateCheck;
        set
        {
            if (value != _settings.AllowOnlineUpdateCheck)
            {
                _settings.AllowOnlineUpdateCheck = value;
                _saveSettingsNow?.Invoke();
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanCheckAppUpdates));
                CheckAppUpdatesCommand.NotifyCanExecuteChanged();
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppUpdateMessage))]
    public partial string AppUpdateMessage { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppUpdateAssets))]
    public partial string AppUpdateAssetSummary { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppUpdateReleaseUrl))]
    public partial string AppUpdateReleaseUrl { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckAppUpdates))]
    [NotifyPropertyChangedFor(nameof(CheckAppUpdatesText))]
    public partial bool IsCheckingAppUpdates { get; private set; }

    public bool HasAppUpdateMessage => AppUpdateMessage.Length > 0;
    public bool HasAppUpdateAssets => AppUpdateAssetSummary.Length > 0;
    public bool HasAppUpdateReleaseUrl => AppUpdatePolicy.IsSafeReleasePageUrl(AppUpdateReleaseUrl);
    public bool CanCheckAppUpdates => !IsPackagedMsix && _appUpdateChecker is not null && AllowOnlineUpdateCheck && !IsCheckingAppUpdates;
    public string CheckAppUpdatesText => Loc.Get(IsCheckingAppUpdates ? "Settings_CheckingAppUpdates" : "Settings_CheckAppUpdates");

    [RelayCommand(CanExecute = nameof(CanCheckAppUpdates))]
    private async Task CheckAppUpdatesAsync()
    {
        if (IsPackagedMsix || _appUpdateChecker is null)
        {
            return;
        }

        IsCheckingAppUpdates = true;
        CheckAppUpdatesCommand.NotifyCanExecuteChanged();
        AppUpdateReleaseUrl = "";
        AppUpdateAssetSummary = "";
        try
        {
            var res = await _appUpdateChecker.CheckForUpdatesAsync(AllowOnlineUpdateCheck, CancellationToken.None);
            AppUpdateMessage = res.Status switch
            {
                AppUpdateCheckStatus.DisabledOffline => Loc.Get("Settings_UpdateOffline"),
                AppUpdateCheckStatus.UpToDate => Loc.Format("Settings_UpdateUpToDate", res.CurrentVersion),
                AppUpdateCheckStatus.UpdateAvailable => Loc.Format("Settings_UpdateAvailable", res.LatestVersion ?? "", res.CurrentVersion),
                AppUpdateCheckStatus.Cancelled => Loc.Get("Settings_UpdateFailed"),
                _ => res.Error ?? Loc.Get("Settings_UpdateFailed"),
            };

            if (res.Status == AppUpdateCheckStatus.UpdateAvailable && AppUpdatePolicy.IsSafeReleasePageUrl(res.ReleasePageUrl))
            {
                AppUpdateReleaseUrl = res.ReleasePageUrl!;
            }

            if (res.Assets.Count > 0)
            {
                var shaLines = res.Assets
                    .Where(a => !string.IsNullOrWhiteSpace(a.Sha256Digest))
                    .Take(4)
                    .Select(a => $"{a.Name}: {a.Sha256Digest}");
                AppUpdateAssetSummary = string.Join(Environment.NewLine, shaLines);
            }
        }
        finally
        {
            IsCheckingAppUpdates = false;
            CheckAppUpdatesCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void OpenAppReleasePage()
    {
        if (IsPackagedMsix || !AppUpdatePolicy.IsSafeReleasePageUrl(AppUpdateReleaseUrl))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(AppUpdateReleaseUrl) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            AppUpdateMessage = Loc.Get("Cockpit_OpenFailed");
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRulePackMessage))]
    public partial string RulePackMessage { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanImportRulePack))]
    [NotifyPropertyChangedFor(nameof(CanCheckRuleUpdates))]
    [NotifyPropertyChangedFor(nameof(CheckRuleUpdatesText))]
    public partial bool IsCheckingRuleUpdates { get; private set; }

    public bool HasRulePackMessage => RulePackMessage.Length > 0;

    public bool HasActiveRulePack => _getActiveRules?.Invoke().ActivePack is not null;

    public bool CanImportRulePack => _importRulePack is not null && !IsCheckingRuleUpdates;

    public bool CanResetRulePack => _resetRulePack is not null && !IsCheckingRuleUpdates;

    public bool CanCheckRuleUpdates => _checkRuleUpdatesAsync is not null && AllowOnlineRuleCheck && !IsCheckingRuleUpdates;

    public string CheckRuleUpdatesText => Loc.Get(IsCheckingRuleUpdates ? "Settings_CheckingRuleUpdates" : "Settings_CheckRuleUpdates");

    public string RulePackStatusText
    {
        get
        {
            if (_getActiveRules?.Invoke() is not { } active)
            {
                return Loc.Format("Settings_RulePackBuiltIn", ScanRules.Version, RuleCatalogCountFallback());
            }

            if (active.ActivePack is { } pack)
            {
                return Loc.Format("Settings_RulePackActive", pack.RulesVersion, pack.Revision, active.Rules.Count);
            }

            return active.FallbackStatus is not RulePackStatus.BuiltIn and not RulePackStatus.Ok
                ? Loc.Format("Settings_RulePackFallback", active.RulesVersion, Loc.Get("RulePackMsg_" + active.FallbackStatus))
                : Loc.Format("Settings_RulePackBuiltIn", active.RulesVersion, active.Rules.Count);
        }
    }

    private static int RuleCatalogCountFallback() => ScanRules.Default.Count;

    [RelayCommand(CanExecute = nameof(CanImportRulePack))]
    private void ImportRulePack()
    {
        if (_importRulePack is null)
        {
            return;
        }

        if (Scan.IsScanning || Overlay.IsRunning)
        {
            RulePackMessage = Loc.Get("RulePackMsg_Busy");
            return;
        }

        var path = _pickRulePackFile?.Invoke();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var (status, active) = _importRulePack(path);
        RulePackMessage = FormatRulePackStatus(status, active);
        NotifyRulePackChanged();
    }

    [RelayCommand(CanExecute = nameof(CanCheckRuleUpdates))]
    private async Task CheckRuleUpdatesAsync()
    {
        if (_checkRuleUpdatesAsync is null)
        {
            return;
        }

        if (Scan.IsScanning || Overlay.IsRunning)
        {
            RulePackMessage = Loc.Get("RulePackMsg_Busy");
            return;
        }

        IsCheckingRuleUpdates = true;
        ImportRulePackCommand.NotifyCanExecuteChanged();
        CheckRuleUpdatesCommand.NotifyCanExecuteChanged();
        ResetRulePackCommand.NotifyCanExecuteChanged();
        try
        {
            var (status, active) = await _checkRuleUpdatesAsync(AllowOnlineRuleCheck, CancellationToken.None);
            RulePackMessage = FormatRulePackStatus(status, active);
        }
        finally
        {
            IsCheckingRuleUpdates = false;
            ImportRulePackCommand.NotifyCanExecuteChanged();
            CheckRuleUpdatesCommand.NotifyCanExecuteChanged();
            ResetRulePackCommand.NotifyCanExecuteChanged();
            NotifyRulePackChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanResetRulePack))]
    private void ResetRulePack()
    {
        if (_resetRulePack is null)
        {
            return;
        }

        if (Scan.IsScanning || Overlay.IsRunning || IsCheckingRuleUpdates)
        {
            RulePackMessage = Loc.Get("RulePackMsg_Busy");
            return;
        }

        var (status, active) = _resetRulePack();
        RulePackMessage = FormatRulePackStatus(status, active);
        NotifyRulePackChanged();
    }

    private void NotifyRulePackChanged()
    {
        OnPropertyChanged(nameof(RulePackStatusText));
        OnPropertyChanged(nameof(HasActiveRulePack));
        OnPropertyChanged(nameof(CanImportRulePack));
        OnPropertyChanged(nameof(CanResetRulePack));
        OnPropertyChanged(nameof(CanCheckRuleUpdates));
    }

    private static string FormatRulePackStatus(RulePackStatus status, ActiveRuleSet active) =>
        status == RulePackStatus.Ok && active.ActivePack is { } pack
            ? Loc.Format("RulePackMsg_Ok", pack.RulesVersion, pack.Revision)
            : Loc.Get("RulePackMsg_" + status);

    public HealthSnapshot Snapshot { get; private set; }
    public NavItem Home { get; }
    public NavItem CheckTab { get; }
    public NavItem Security { get; }
    public NavItem MoreItem { get; }
    public NavItem PopupsItem { get; }
    public NavItem ContextMenuItem { get; }
    public NavItem HistoryItem { get; }
    public NavItem SettingsItem { get; }
    public IReadOnlyList<NavItem> Modules { get; }
    public IReadOnlyList<IssueRow> Issues { get; private set; }
    public bool HasIssues => Issues.Count > 0;
    public bool HasNoIssues => Issues.Count == 0;
    // Built once: a new list on every navigation would recreate the tabs and drop keyboard focus.
    public IReadOnlyList<NavItem> ClassicTabs { get; }

    public string DiskFree => Gb(Snapshot.DiskFreeGb);
    public string DiskTotal => Snapshot.CheckedAt is { } ts
        ? Loc.Format("Home_DiskTotalLive", Gb(Snapshot.DiskTotalGb), ts.LocalDateTime.ToString("t"))
        : Loc.Format("Home_DiskTotal", Gb(Snapshot.DiskTotalGb));
    public string CheckedAtText => Snapshot.CheckedAt is { } ts
        ? Loc.Format("Classic_CheckedAtLive", ts.LocalDateTime.ToString("t"))
        : Loc.Get("Classic_CheckedAt");
    public GridLength OtherWidth => Star(Snapshot.OtherUsedGb);
    public GridLength ReviewWidth => Star(Snapshot.NeedsReviewGb);
    public GridLength CleanWidth => Star(Snapshot.CleanableGb);
    public GridLength FreeWidth => Star(Snapshot.DiskFreeGb);
    public string LegendOther => Loc.Format("Legend_Other", Gb(Snapshot.OtherUsedGb));
    public string LegendReview => Loc.Format("Legend_Review", Gb(Snapshot.NeedsReviewGb));
    public string LegendClean => Loc.Format("Legend_Clean", Gb(Snapshot.CleanableGb));
    public string LegendFree => Loc.Format("Legend_Free", Gb(Snapshot.DiskFreeGb));
    public int Score => Snapshot.Score;
    public string ScoreName => Loc.Format("Score_Name", Snapshot.Score);
    public Weather Weather => Snapshot.Weather;
    public string WeatherText => Loc.Get("Weather_" + Snapshot.Weather);
    public string ScoreTitle => Snapshot.Issues.Count switch
    {
        0 => Loc.Get("Classic_TitlePerfect"),
        1 => Loc.Get("Classic_TitleOne"),
        var count => Loc.Format("Classic_Title", count),
    };

    [ObservableProperty]
    public partial Page CurrentPage { get; private set; }

    public bool IsHome => CurrentPage == Page.Home;
    public bool IsSettings => CurrentPage == Page.Settings;
    public bool IsSecurity => CurrentPage == Page.Security;
    // Security, cleanup, plans (and live pages when real readers are attached) show this PC.
    public bool ShowsThisPc =>
        CurrentPage is Page.Security or Page.Popups or Page.CleanupHub or Page.Cleanup or Page.Space or Page.SystemClean or Page.TidyTools or Page.Plans or Page.Network or Page.Hardware or Page.More or Page.ContextMenu or Page.Services or Page.Toolbox or Page.Diagnostics or Page.DevEnv
        || (CurrentPage == Page.Home && IsRealHome)
        || (CurrentPage == Page.History && History.IsReal)
        || (CurrentPage == Page.Boost && Boost.IsReal)
        || (CurrentPage == Page.Startup && Startup.IsReal)
        || (CurrentPage == Page.Uninstall && Uninstall.IsReal)
        || (CurrentPage == Page.Leftovers && Leftovers.IsReal);
    public string WindowTitle => Loc.Get(ShowsThisPc ? "AppTitle" : "AppTitleSample");
    public string FooterNote => Loc.Get(
        !ShowsThisPc ? "Classic_SampleNote"
        : Overlay.CanExecuteReal && CurrentPage is Page.Cleanup or Page.Plans or Page.History
            ? (Overlay.IsTestRoot ? "Classic_TestCleanNote" : "Classic_AlphaCleanNote")
        : "Classic_RealNote");
    public bool IsCleanupHub => CurrentPage == Page.CleanupHub;
    public bool IsSystemClean => CurrentPage == Page.SystemClean;
    public bool IsTidyTools => CurrentPage == Page.TidyTools;
    public bool IsNetwork => CurrentPage == Page.Network;
    public bool IsHardware => CurrentPage == Page.Hardware;
    public bool IsMore => CurrentPage == Page.More;
    public bool IsPopups => CurrentPage == Page.Popups;
    public bool IsContextMenu => CurrentPage == Page.ContextMenu;
    public bool IsServices => CurrentPage == Page.Services;
    public bool IsToolbox => CurrentPage == Page.Toolbox;
    public bool IsDiagnostics => CurrentPage == Page.Diagnostics;
    public bool IsDevEnv => CurrentPage == Page.DevEnv;
    public bool IsSpace => CurrentPage == Page.Space;
    public bool IsPlans => CurrentPage == Page.Plans;
    public bool IsWizard => CurrentPage == Page.Wizard;
    // The classic interface shows cleanup as the large-text checklist, not the workbench.
    public bool IsWorkbench => CurrentPage == Page.Cleanup && !IsClassic;
    public bool IsReport => CurrentPage == Page.Report || (CurrentPage == Page.Cleanup && IsClassic);
    // The classic cleanup page shows the scan's state until there is a list.
    public bool ShowReportState => Report.CleanupOnly && Scan.ShowState;
    public bool ShowReportList => !ShowReportState;
    public bool IsBoost => CurrentPage == Page.Boost;
    public bool IsStartup => CurrentPage == Page.Startup;
    public bool IsUninstall => CurrentPage == Page.Uninstall;
    public bool IsLeftovers => CurrentPage == Page.Leftovers;
    public bool IsHistory => CurrentPage == Page.History;
    public bool IsScrolling => !IsWorkbench && !IsReport && !IsHome && !IsWizard;

    private IEnumerable<NavItem> AllItems => [Home, Security, .. Modules, MoreItem, SettingsItem];
    public IReadOnlyList<Choice<ShellMode>> Shells { get; } =
    [
        new(ShellMode.Simple, Loc.Get("Shell_Simple")),
        new(ShellMode.Classic, Loc.Get("Shell_Classic")),
    ];

    public IReadOnlyList<Choice<AppTheme>> Themes { get; } =
    [
        new(AppTheme.System, Loc.Get("Theme_System")),
        new(AppTheme.Light, Loc.Get("Theme_Light")),
        new(AppTheme.Dark, Loc.Get("Theme_Dark")),
    ];

    // Language names are shown in their own language, so they are not translated.
    public IReadOnlyList<Choice<string>> Languages { get; } =
    [
        new("", Loc.Get("Language_System")),
        new("en", "English"),
        new("zh-Hans", "简体中文"),
        new("zh-Hant", "繁體中文"),
        new("de", "Deutsch"),
        new(PseudoText.Code, Loc.Get("Language_Pseudo")),
    ];

    public ShellMode SelectedShell
    {
        get => _settings.Shell ?? ShellMode.Simple;
        set { if (value != SelectedShell) { _settings.Shell = value; _rebuild(); } }
    }

    public AppTheme SelectedTheme
    {
        get => _settings.Theme;
        set { if (value != _settings.Theme) { _settings.Theme = value; _rebuild(); } }
    }

    public IReadOnlyList<ThemeStyleOption> ThemeStyles
    {
        get
        {
            var externalDir = IsRealHome ? ThemeStyleRegistry.DefaultExternalThemesDirectory : null;
            var currentId = ThemeStyleRegistry.Resolve(_settings.ThemeStyle, externalDir).Id;
            return ThemeStyleRegistry.GetAll(externalDir)
                .Select(def => new ThemeStyleOption(
                    Id: def.Id,
                    Name: def.NameKey.Length > 0 ? Loc.Get(def.NameKey) : def.FallbackName,
                    Description: def.DescriptionKey.Length > 0 ? Loc.Get(def.DescriptionKey) : def.FallbackDescription,
                    PreviewBrush: PreviewOf(def),
                    PrimaryBrush: ParseFrozenBrush(def.PreviewPrimaryHex),
                    SecondaryBrush: ParseFrozenBrush(def.PreviewSecondaryHex),
                    SurfaceBrush: ParseFrozenBrush(def.PreviewSurfaceHex),
                    IsSelected: string.Equals(def.Id, currentId, StringComparison.OrdinalIgnoreCase),
                    AutomationId: $"Settings_ThemeStyle_{def.Id}"))
                .ToList();
        }
    }

    // A small copy of the style's banner; styles without one show their colour.
    private static System.Windows.Media.Brush PreviewOf(ThemeStyleDefinition style)
    {
        var path = style.Artwork.PackFolder switch
        {
            "Assets/Sky" => "Assets/Sky/fair-day.jpg",
            { Length: > 0 } pack => pack + "/day.jpg",
            _ => null,
        };
        if (path is not null)
        {
            try
            {
                var image = new System.Windows.Media.Imaging.BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri($"pack://application:,,,/openPCManager;component/{path}");
                image.DecodePixelWidth = 260;
                image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                var picture = new System.Windows.Media.ImageBrush(image)
                {
                    Stretch = System.Windows.Media.Stretch.UniformToFill,
                    AlignmentX = System.Windows.Media.AlignmentX.Right,
                };
                picture.Freeze();
                return picture;
            }
            catch (Exception e) when (e is System.IO.IOException or UriFormatException or NotSupportedException)
            {
                // Outside the running app (unit tests) there is no resource to load.
            }
        }

        return ParseFrozenBrush(style.PreviewPrimaryHex);
    }

    [RelayCommand]
    private void SelectThemeStyle(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || !ThemeStyleRegistry.IsValidId(id))
        {
            return;
        }

        if (!string.Equals(_settings.ThemeStyle, id, StringComparison.OrdinalIgnoreCase))
        {
            _settings.ThemeStyle = id;
            _rebuild();
        }
    }

    private static System.Windows.Media.SolidColorBrush ParseFrozenBrush(string hex)
    {
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        var brush = new System.Windows.Media.SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public string SelectedLanguage
    {
        get => _settings.Language ?? "";
        set
        {
            if (value != SelectedLanguage)
            {
                _settings.Language = value.Length == 0 ? null : value;
                _rebuild();
            }
        }
    }

    [RelayCommand]
    private void Navigate(Page page)
    {
        if (page == Page.Report || page == Page.Cleanup)
        {
            Report.CleanupOnly = page == Page.Cleanup;
        }
        else if (page == Page.Wizard)
        {
            Wizard.Restart();
        }

        if (page == Page.Security && CurrentPage == Page.Security && Cockpit.ActiveTab != CockpitTab.Overview)
        {
            Cockpit.BackToHubCommand.Execute(null);
        }

        CurrentPage = page;

        if (page == Page.Network)
        {
            _ = Network.EnsureLoadedAsync();
        }
        else if (page == Page.Hardware)
        {
            _ = Hardware.EnsureLoadedAsync();
        }
        else if (page == Page.SystemClean)
        {
            _ = SystemClean.EnsureLoadedAsync();
        }
        else if (page == Page.Services)
        {
            _ = Services.EnsureLoadedAsync();
        }
        else if (page == Page.ContextMenu)
        {
            ContextMenu.LoadExtendedAudit();
        }
        else if (page == Page.History)
        {
            History.Load();
        }
        else if (page == Page.DevEnv)
        {
            _ = DevEnv.EnsureLoadedAsync();
        }

        // Sub-pages keep their parent highlighted.
        var highlight = page switch
        {
            Page.Cleanup or Page.Space or Page.Plans or Page.SystemClean or Page.TidyTools => Page.CleanupHub,
            Page.Leftovers or Page.History or Page.Popups or Page.ContextMenu or Page.Services or Page.Toolbox or Page.Diagnostics or Page.DevEnv => Page.More,
            Page.Report or Page.Wizard => Page.Home,
            _ => page,
        };
        foreach (var item in AllItems.Append(CheckTab))
        {
            item.IsSelected = item.Page == highlight;
        }

        OnPropertyChanged(string.Empty);
    }

    private IReadOnlyList<RecoveryCenterItem> BuildRecoveryCenterItems(
        OperationJournal? journal,
        QuarantineStore? quarantine,
        IEnvPathManager? envPathManager,
        UserEnvPathEngine? userEnvPathEngine,
        Func<IReadOnlyList<EnvPathBackupRecord>>? loadMachineEnvBackups,
        IHostsEditorManager? hostsEditorManager,
        Func<bool>? hasUserProxyBackup,
        Func<IReadOnlyList<LeftoverBackupRecord>>? loadLeftoverBackups,
        Func<IReadOnlyList<LeftoverBackupRecord>>? loadAdminLeftoverBackups,
        Func<HashSet<string>>? listUserContextMenuBackups,
        Func<HashSet<string>>? listMachineContextMenuBackups,
        bool isInstalledBuild,
        bool canExecuteMachineEnvPath,
        bool canExecuteHosts,
        bool canExecuteNetworkFix)
    {
        var items = new List<RecoveryCenterItem>();
        try
        {
            if (quarantine is not null)
            {
                foreach (var q in quarantine.List(out _))
                {
                    var daysLeft = Math.Max(0, (int)Math.Ceiling((q.ExpiresAt - DateTimeOffset.UtcNow).TotalDays));
                    items.Add(new RecoveryCenterItem(
                        q.Id,
                        RecoverySourceKind.Quarantine,
                        RecoveryCategory.Quarantine,
                        q.QuarantinedAt,
                        Loc.Format("History_QuarantineItem", Loc.Get("Item_" + q.RuleId)),
                        Text.Size(q.Bytes),
                        RecoveryCapability.DirectRestore,
                        q.Id,
                        Loc.Format("History_Left", daysLeft),
                        q.Bytes));
                }
            }
        }
        catch (Exception) { }

        try
        {
            if (envPathManager is not null && userEnvPathEngine is not null
                && envPathManager.TryLoadBackups(userEnvPathEngine.BackupPath, out var uRecords, out _))
            {
                foreach (var r in uRecords.Where(x => x.Scope == EnvPathScope.User).OrderByDescending(x => x.CreatedAtUtc).Take(10))
                {
                    items.Add(new RecoveryCenterItem(
                        r.BackupId,
                        RecoverySourceKind.EnvPathUser,
                        RecoveryCategory.SystemSettings,
                        r.CreatedAtUtc,
                        Loc.Get("Recovery_Source_EnvPathUser"),
                        r.Note ?? Loc.Get("Toolbox_EnvUserPath"),
                        RecoveryCapability.DirectRestore,
                        r.BackupId));
                }
            }
        }
        catch (Exception) { }

        try
        {
            if (loadMachineEnvBackups is not null)
            {
                foreach (var r in loadMachineEnvBackups().Where(x => x.Scope == EnvPathScope.Machine).OrderByDescending(x => x.CreatedAtUtc).Take(10))
                {
                    items.Add(new RecoveryCenterItem(
                        r.BackupId,
                        RecoverySourceKind.EnvPathMachine,
                        RecoveryCategory.SystemSettings,
                        r.CreatedAtUtc,
                        Loc.Get("Recovery_Source_EnvPathMachine"),
                        r.Note ?? Loc.Get("Toolbox_EnvMachinePath"),
                        isInstalledBuild && canExecuteMachineEnvPath ? RecoveryCapability.DirectRestore : RecoveryCapability.InstalledOnly,
                        r.BackupId));
                }
            }
        }
        catch (Exception) { }

        try
        {
            if (hostsEditorManager is not null)
            {
                foreach (var s in hostsEditorManager.ListSnapshots().Take(10))
                {
                    items.Add(new RecoveryCenterItem(
                        s.SnapshotId,
                        RecoverySourceKind.HostsSnapshot,
                        RecoveryCategory.SystemSettings,
                        s.CreatedAtUtc,
                        Loc.Get("Recovery_Source_HostsSnapshot"),
                        Text.Size(s.SizeBytes),
                        isInstalledBuild && canExecuteHosts ? RecoveryCapability.DirectRestore : RecoveryCapability.InstalledOnly,
                        s.SnapshotId,
                        Bytes: s.SizeBytes));
                }
            }
        }
        catch (Exception) { }

        try
        {
            if (hasUserProxyBackup?.Invoke() == true)
            {
                items.Add(new RecoveryCenterItem(
                    "proxy-hkcu",
                    RecoverySourceKind.NetworkProxy,
                    RecoveryCategory.SystemSettings,
                    DateTimeOffset.UtcNow,
                    Loc.Get("Recovery_Source_NetworkProxy"),
                    Loc.Get("Recovery_ProxyDetail"),
                    canExecuteNetworkFix ? RecoveryCapability.DirectRestore : RecoveryCapability.ManageInPage));
            }
        }
        catch (Exception) { }

        try
        {
            if (loadLeftoverBackups is not null)
            {
                foreach (var b in loadLeftoverBackups().Take(10))
                {
                    items.Add(new RecoveryCenterItem(
                        b.Id,
                        RecoverySourceKind.LeftoverBackup,
                        RecoveryCategory.SystemSettings,
                        b.BackedUpAt,
                        Loc.Get("Recovery_Source_LeftoverBackup"),
                        b.Name,
                        RecoveryCapability.ManageInPage,
                        b.Id));
                }
            }

            if (loadAdminLeftoverBackups is not null)
            {
                foreach (var b in loadAdminLeftoverBackups().Take(10))
                {
                    items.Add(new RecoveryCenterItem(
                        b.Id,
                        RecoverySourceKind.LeftoverBackup,
                        RecoveryCategory.SystemSettings,
                        b.BackedUpAt,
                        Loc.Get("Recovery_Source_LeftoverBackup"),
                        b.Name,
                        isInstalledBuild ? RecoveryCapability.ManageInPage : RecoveryCapability.InstalledOnly,
                        b.Id));
                }
            }
        }
        catch (Exception) { }

        try
        {
            if (listUserContextMenuBackups is not null)
            {
                foreach (var id in listUserContextMenuBackups().Take(10))
                {
                    items.Add(new RecoveryCenterItem(
                        id,
                        RecoverySourceKind.ContextMenuBackup,
                        RecoveryCategory.SystemSettings,
                        DateTimeOffset.UtcNow,
                        Loc.Get("Recovery_Source_ContextMenuBackup"),
                        id,
                        RecoveryCapability.ManageInPage,
                        id));
                }
            }

            if (listMachineContextMenuBackups is not null)
            {
                foreach (var id in listMachineContextMenuBackups().Take(10))
                {
                    items.Add(new RecoveryCenterItem(
                        id,
                        RecoverySourceKind.ContextMenuBackup,
                        RecoveryCategory.SystemSettings,
                        DateTimeOffset.UtcNow,
                        Loc.Get("Recovery_Source_ContextMenuBackup"),
                        id,
                        isInstalledBuild ? RecoveryCapability.ManageInPage : RecoveryCapability.InstalledOnly,
                        id));
                }
            }
        }
        catch (Exception) { }

        try
        {
            if (journal is not null)
            {
                foreach (var op in journal.LoadAll(out _).Take(20))
                {
                    var isRecycle = op.PlanId is "recycle-largefile" or "recycle-duplicatefile";
                    var titleKey = op.PlanId switch
                    {
                        "recycle-largefile" => "History_RecycledLargeFiles",
                        "recycle-duplicatefile" => "History_RecycledDuplicates",
                        _ => "History_RealClean",
                    };
                    var doneCount = op.Items.Count(i => i.State is JournalItemState.Deleted or JournalItemState.Quarantined);
                    items.Add(new RecoveryCenterItem(
                        op.OperationId.ToString("N"),
                        RecoverySourceKind.OperationLog,
                        RecoveryCategory.CleanupLog,
                        op.StartedAt,
                        Loc.Get(titleKey),
                        op.ProcessedBytes > 0
                            ? $"{Loc.Format("History_Items", doneCount)} · {Text.Size(op.ProcessedBytes)}"
                            : Loc.Format("History_Items", doneCount),
                        isRecycle ? RecoveryCapability.RecycleBinOnly : RecoveryCapability.Irreversible,
                        ExpiryText: Loc.Get("History_Status" + op.Status),
                        Bytes: op.ProcessedBytes));
                }
            }
        }
        catch (Exception) { }

        return items;
    }

    private void InvokeRecoveryCenterItem(
        RecoveryCenterItem item,
        QuarantineStore? quarantine,
        UserEnvPathEngine? userEnvPathEngine,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeMachineEnvPath,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeHosts,
        Func<ApprovedNetworkFix, NetworkFixResult>? executeNetworkFix)
    {
        switch (item.Source)
        {
            case RecoverySourceKind.Quarantine when quarantine is not null && item.TargetKey is { Length: > 0 } entryId:
                Overlay.RequestRestoreQuarantine(
                    entryId,
                    item.Title,
                    item.Bytes,
                    (approved, cancel) => quarantine.Restore(approved, cancel),
                    msg => { History.Load(); });
                break;

            case RecoverySourceKind.EnvPathUser when userEnvPathEngine is not null && item.TargetKey is { Length: > 0 } backupId:
                Overlay.RequestUserEnvPathChange(
                    new UserEnvPathChangeRequest(NewRawPath: null, RestoreBackupId: backupId),
                    Loc.Format("Toolbox_EnvRestoreSummary", backupId),
                    [new ResultLine(item.Title, backupId)],
                    userEnvPathEngine.Execute,
                    onFinished: () => History.Load());
                break;

            case RecoverySourceKind.EnvPathMachine when IsInstalledBuild && executeMachineEnvPath is not null && item.TargetKey is { Length: > 0 } backupId:
                Overlay.RequestHelperAction(
                    HelperRequest.RestoreMachineEnvPath(backupId),
                    $"envpath-restore:{backupId}",
                    Loc.Format("Toolbox_EnvRestoreSummary", backupId),
                    [new ResultLine(item.Title, backupId)],
                    "Toolbox_EnvConfirmNote",
                    executeMachineEnvPath,
                    onFinished: () => History.Load());
                break;

            case RecoverySourceKind.HostsSnapshot when IsInstalledBuild && executeHosts is not null && item.TargetKey is { Length: > 0 } snapshotId:
                Overlay.RequestHelperAction(
                    HelperRequest.RestoreHostsSnapshot(snapshotId, allowCriticalDomains: false),
                    $"hosts-restore:{snapshotId}",
                    Loc.Format("Toolbox_HostsRestoreSummary", snapshotId),
                    [new ResultLine(item.Title, snapshotId)],
                    "Toolbox_HostsConfirmNote",
                    executeHosts,
                    onFinished: () => History.Load());
                break;

            case RecoverySourceKind.NetworkProxy when executeNetworkFix is not null:
                Overlay.RequestNetworkFix(
                    new NetworkFixRequest(NetworkFixKind.RestoreUserProxy),
                    Loc.Get("Network_RestoreProxy"),
                    Loc.Get("Network_RestoreProxySummary"),
                    executeNetworkFix,
                    onFinished: _ => History.Load());
                break;

            case RecoverySourceKind.LeftoverBackup:
                Navigate(Page.Leftovers);
                break;
            case RecoverySourceKind.ContextMenuBackup:
                Navigate(Page.ContextMenu);
                break;
            case RecoverySourceKind.StartupBackup:
                Navigate(Page.Startup);
                break;
            case RecoverySourceKind.HardeningBackup:
                Cockpit.OpenHardeningTabCommand.Execute(null);
                Navigate(Page.Security);
                break;
            case RecoverySourceKind.ServiceBackup:
                Navigate(Page.Services);
                break;
        }
    }

    private void NavigateFromPalette(Page page) => Navigate(page);

    private void PlanFor(double targetGb)
    {
        Plans.Request(targetGb);
        Navigate(Page.Plans);
    }
    private bool CanSwitchShell() => !Overlay.IsRunning;

    [RelayCommand(CanExecute = nameof(CanSwitchShell))]
    private void SwitchShell() =>
        SelectedShell = SelectedShell == ShellMode.Simple ? ShellMode.Classic : ShellMode.Simple;

    private IssueRow ToRow(HealthIssue issue)
    {
        var deduction = issue.Deduction == 1
            ? Loc.Get("Classic_DeductionOne")
            : Loc.Format("Classic_Deduction", issue.Deduction);
        return issue.Kind switch
        {
            IssueKind.LowDiskSpace => new(Loc.Format("Issue_Disk", Gb(Snapshot.CleanableGb)), deduction, Loc.Get("Action_Clean"), Page.Cleanup, Art.Clean),
            IssueKind.SlowStartup => new(
                Snapshot.StartupSuggested == 1 ? Loc.Get("Issue_StartupOne") : Loc.Format("Issue_Startup", Snapshot.StartupSuggested),
                deduction, Loc.Get("Action_View"), Page.Startup, Art.Startup),
            IssueKind.Leftovers => new(
                Snapshot.Leftovers == 1 ? Loc.Get("Issue_LeftoversOne") : Loc.Format("Issue_Leftovers", Snapshot.Leftovers),
                deduction, Loc.Get("Action_Handle"), Page.Leftovers, Art.Leftovers),
            _ => throw new ArgumentOutOfRangeException(nameof(issue)),
        };
    }

    private static string Gb(double value) => Text.Gb(value);

    private static GridLength Star(double value) => new(value, GridUnitType.Star);

    private static bool IsWinGetAppRunning(string displayName, string packageId)
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static void AddToken(HashSet<string> set, string? raw, int minLen = 3)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            var cleaned = new string(raw.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            if (cleaned.Length >= minLen)
            {
                set.Add(cleaned);
            }
        }

        if (!string.IsNullOrWhiteSpace(packageId))
        {
            var leaf = packageId.Split('.').LastOrDefault();
            if (!string.IsNullOrWhiteSpace(leaf))
            {
                var trimmedLeaf = leaf.Trim().ToLowerInvariant();
                if (trimmedLeaf.Length >= 3)
                {
                    candidates.Add(trimmedLeaf);
                }

                AddToken(candidates, leaf);
            }
        }

        if (!string.IsNullOrWhiteSpace(displayName))
        {
            AddToken(candidates, displayName);
            var firstWord = displayName.Split([' ', '-', '_', '(', ')'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            AddToken(candidates, firstWord, minLen: 4);
        }

        if (candidates.Count == 0)
        {
            return false;
        }

        System.Diagnostics.Process[]? procs = null;
        try
        {
            procs = System.Diagnostics.Process.GetProcesses();
            foreach (var p in procs)
            {
                string? name;
                try
                {
                    name = p.ProcessName;
                }
                catch
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var lower = name.ToLowerInvariant();
                var stripped = new string(lower.Where(char.IsLetterOrDigit).ToArray());
                if (candidates.Contains(lower) || (stripped.Length >= 3 && candidates.Contains(stripped)))
                {
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            if (procs is not null)
            {
                foreach (var p in procs)
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }

        return false;
    }
}
