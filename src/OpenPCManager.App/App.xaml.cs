using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenPCManager.App.ViewModels;
using OpenPCManager.App.Views;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Diagnostics;
using OpenPCManager.Core.Hardening;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Popups;
using OpenPCManager.Core.Scan;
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
using Wpf.Ui.Appearance;

namespace OpenPCManager.App;

public partial class App : Application
{
    private SettingsStore _store = null!;
    private AppSettings _settings = null!;
    private Window? _window;
    private Page _page = Page.Home;
    private MainViewModel? _main;
    private ScanSession _scan = null!;
    private RulePackStore _rulePackStore = null!;
    private ActiveRuleSet _activeRules = new(RuleCatalog.All, ScanRules.Version, null);
    private string? _lastRulePackMessage;
    private SpaceSession _space = null!;
    private LargeFileSession _largeFiles = null!;
    private DuplicateFileSession _duplicates = null!;
    private PopupEngine _popupEngine = null!;
    private PopupMonitor? _popupMonitor;
    private TrayHost? _trayHost;
    private TrayFlyoutWindow? _trayFlyout;
    private DesktopMonitorWindow? _desktopMonitor;
    private TrayViewModel? _trayVm;
    private bool _isRebuilding;
    private bool _isHidingToTray;
    private bool _isExiting;
    private bool _bootNotificationChecked;
    private string? _lastBalloonKind;
    private string? _testSpaceRoot;
    private Task? _scanning;
    private Task? _spaceScanning;
    private Task? _largeFilesScanning;
    private Task? _duplicatesScanning;
    private Task? _bootLoading;
    private Task? _appStorageScanning;
    private Task? _opening;
    private Func<string, PlanFileResult> _openPlan = null!;
    private Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>? _executeClean;
    private OperationJournal? _journal;
    private QuarantineStore? _quarantine;
    private Risk _maxExecutableRisk = Risk.Review;
    private bool _isTestRoot;
    private IProcessReader? _processReader;
    private Func<ApprovedProcessClose, IReadOnlyList<BackgroundAppGroup>, CancellationToken, IProgress<(int, int, string)>, ProcessCloseSummary>? _executeProcessClose;
    private IStartupReader? _startupReader;
    private Func<ApprovedStartupChange, CancellationToken, StartupChangeSummary>? _executeStartup;
    private AppRuntimeEnvironment _runtimeEnv = new(false, false, null);
    private Func<DefenderPuaBackupRecord?>? _readPuaBackup;
    private Func<ApprovedHelperAction, ProtectionMode, CancellationToken, HelperResponse>? _executePua;
    private Func<ApprovedHelperAction, StartupEntry, CancellationToken, HelperResponse>? _executeMachineStartup;
    private Func<string, StartupBackupRecord?>? _readStartupBackup;
    private IInstalledAppReader? _installedAppReader;
    private Func<ApprovedUninstall, CancellationToken, UninstallResult>? _executeUninstall;
    private ILeftoverReader? _leftoverReader;
    private Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? _executeLeftoverRemove;
    private Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? _executeLeftoverRestore;
    private Func<IReadOnlyList<LeftoverBackupRecord>>? _loadLeftoverBackups;
    private Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeMachineLeftover;
    private Func<IReadOnlyList<LeftoverBackupRecord>>? _loadAdminLeftoverBackups;
    private IDefenderScanner? _defenderScanner;
    private IHardeningReader? _hardeningReader;
    private Func<ApprovedHardeningChange, HardeningChangeResult>? _executeUserHardening;
    private Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeMachineHardening;
    private Func<string, bool>? _hasUserHardeningBackup;
    private Func<string, bool>? _hasMachineHardeningBackup;
    private IContextMenuReader? _contextMenuReader;
    private Func<ApprovedContextMenuChange, ContextMenuChangeResult>? _executeUserContextMenu;
    private Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeMachineContextMenu;
    private Func<string, bool>? _hasUserContextMenuBackup;
    private Func<string, bool>? _hasMachineContextMenuBackup;
    private Func<HashSet<string>>? _listUserContextMenuBackups;
    private Func<HashSet<string>>? _listMachineContextMenuBackups;
    private UninstallDiffEngine? _uninstallDiffEngine;
    private Func<ApprovedUserFileRecycle, CancellationToken, IProgress<(int, int, string)>, UserFileRecycleSummary>? _executeUserFileRecycle;
    private INetworkDiagnosticsReader? _networkReader;
    private Func<ApprovedNetworkFix, NetworkFixResult>? _executeNetworkFix;
    private Func<bool>? _hasUserProxyBackup;
    private IHardwareReader? _hardwareReader;
    private Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeStorageReliability;
    private ISystemCacheReader? _systemCacheReader;
    private Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeSystemCacheClean;
    private Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeThirdPartyService;
    private Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeRepairAction;
    private Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeMachineEnvPath;
    private Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeHosts;
    private Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeDefenderPolicy;
    private Func<IReadOnlyList<EnvPathBackupRecord>>? _loadMachineEnvBackups;
    private ProcessManager? _processManager;
    private IProcessDetailInspector? _processDetailInspector;
    private ISimilarImageScanner? _similarImageScanner;
    private IExtensionStatsAnalyzer? _extensionStatsAnalyzer;
    private SpaceSnapshotStore? _spaceSnapshotStore;
    private IDevEnvInspector? _devEnvInspector;
    private BootHistorySession? _bootHistorySession;
    private AppStorageSession? _appStorageSession;
    private IThirdPartyServiceManager? _thirdPartyServiceManager;
    private IExtendedSystemEstimator? _extendedSystemEstimator;
    private HardwareHistoryStore? _hardwareHistoryStore;
    private IFirewallReadOnlyReader? _firewallReader;
    private IDefenderAdvancedReader? _defenderAdvancedReader;
    private IContextMenuExtendedManager? _contextMenuExtendedManager;
    private IZombieUninstallerDetector? _zombieDetector;
    private IWinGetService? _winGetService;
    private WinGetActionEngine? _winGetActionEngine;
    private IDefenderEventLogReader? _defenderEventLogReader;
    private IPersistenceAuditor? _persistenceAuditor;
    private IPowerDiagReader? _powerDiagReader;
    private IWifiTracerouteReader? _wifiReader;
    private IPeDependencyAnalyzer? _peAnalyzer;
    private IPeSignatureInspector? _peSignatureInspector;
    private IFileLockFinder? _fileLockFinder;
    private IFileHashVerifier? _fileHashVerifier;
    private DpapiHashReputationStore? _hashReputationStore;
    private HashReputationClient? _hashReputationClient;
    private IEnvPathManager? _envPathManager;
    private UserEnvPathEngine? _userEnvPathEngine;
    private IHostsEditorManager? _hostsEditorManager;
    private IEngineSetupManager? _engineSetupManager;
    private IMultiEngineOrchestrator? _multiEngineOrchestrator;
    private IAppUpdateChecker? _appUpdateChecker;
    private TidyScanner? _tidyScanner;
    private IFileReader? _tidyFileReader;
    private Func<ApprovedTidyRecycle, CancellationToken, IProgress<(int, int, string)>, TidyRecycleSummary>? _executeTidyRecycle;
    private IReadOnlyList<string> _defaultShortcutRoots = [];
    private DispatcherTimer? _reminderTimer;
    private bool _reminderInitialCheckDone;

    // Development switches: --shell, --theme, --lang, --page, --size override the saved
    // settings for one run; --screenshot renders the window to a PNG and exits.
    private readonly Dictionary<string, string> _args = [];
    private (ShellMode? Shell, AppTheme Theme, string? Language, string ThemeStyle) _saved;
    private (ShellMode? Shell, AppTheme Theme, string? Language, string ThemeStyle) _switched;
    private bool? _appliedDark;
    private bool? _appliedHighContrast;
    private bool? _appliedGlassEnabled;
    private bool? _appliedEffectsDark;
    private string? _appliedLanguage;
    private string? _appliedThemeStyle;
    private bool _languageInitialized;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        foreach (var pair in e.Args.Chunk(2).Where(p => p.Length == 2))
        {
            _args[pair[0].TrimStart('-')] = pair[1];
        }

        var detectedEnv = RuntimeEnvironmentDetector.Detect(allowHelper: false);
        var isRestrictedBuild = detectedEnv.IsInstalledBuild || detectedEnv.IsPackagedMsix;
        if (isRestrictedBuild)
        {
            _args.Remove("screenshot");
            _args.Remove("settings");
            _args.Remove("plan");
            _args.Remove("open");
            _args.Remove("step");
            _args.Remove("min-mb");
            _args.Remove("min-kb");
            _args.Remove("style");
            _args.Remove("mode");
        }

        _store = new SettingsStore(_args.GetValueOrDefault("settings") ?? SettingsStore.DefaultPath);
        _settings = _store.Load();
        _saved = (_settings.Shell, _settings.Theme, _settings.Language, _settings.ThemeStyle);
        if (_args.TryGetValue("shell", out var shell) && Enum.TryParse<ShellMode>(shell, true, out var mode)) _settings.Shell = mode;
        if (_args.TryGetValue("theme", out var theme) && Enum.TryParse<AppTheme>(theme, true, out var look)) _settings.Theme = look;
        if (_args.TryGetValue("style", out var styleArg) && ThemeStyleRegistry.IsValidId(styleArg)) _settings.ThemeStyle = styleArg;
        if (_args.TryGetValue("lang", out var lang)) _settings.Language = lang;
        if (_args.TryGetValue("page", out var page) && Enum.TryParse<Page>(page, true, out var start)) _page = start;
        _settings.Sanitize();
        _switched = (_settings.Shell, _settings.Theme, _settings.Language, _settings.ThemeStyle);

        if (_args.TryGetValue("scan-root", out var rawRoot))
        {
            var checkEnv = RuntimeEnvironmentDetector.Detect(allowHelper: false);
            if (checkEnv.IsInstalledBuild || checkEnv.IsPackagedMsix)
            {
                Console.Error.WriteLine("Development switch --scan-root is disabled on installed or packaged builds.");
                Shutdown(2);
                return;
            }

            if (!FileCleaner.TryCreateTestScope(rawRoot, out var testScope) || testScope is null)
            {
                // Fail closed: an invalid --scan-root must never fall back to real user directories.
                Console.Error.WriteLine($"Invalid --scan-root: must sit strictly inside %LOCALAPPDATA%\\Temp and contain {CleanScope.TestRootMarkerFileName}.");
                Shutdown(2);
                return;
            }

            _testSpaceRoot = testScope.AllowedRoot;
            _rulePackStore = new RulePackStore(Path.Combine(_testSpaceRoot, "rules", "active-pack.opcm-rules.json"));
            _activeRules = _rulePackStore.LoadActive();
            (_scan, _openPlan, _executeClean, _journal, _quarantine, _maxExecutableRisk, _isTestRoot) = CreateTestScanSession(testScope);
            _runtimeEnv = RuntimeEnvironmentDetector.Detect(allowHelper: false);
        }
        else
        {
            _runtimeEnv = RuntimeEnvironmentDetector.Detect(allowHelper: true);
            _rulePackStore = new RulePackStore(RulePackStore.DefaultPath);
            _activeRules = _rulePackStore.LoadActive();
            (_scan, _openPlan, _executeClean, _journal, _quarantine, _maxExecutableRisk, _isTestRoot) = CreateRealScanSession();
        }
        _space = new SpaceSession((root, progress, cancel) =>
            new SpaceScanner(new FileReader(), TimeProvider.System).Scan(root, cancel, progress));
        var protectedPrefixes = RecycleBinMover.BuildDefaultProtectedPrefixes();
        _largeFiles = new LargeFileSession((root, minBytes, progress, cancel) =>
            new LargeFileScanner(new FileReader(), TimeProvider.System, protectedPrefixes)
                .Scan(root, new LargeFileScanOptions(minBytes), cancel, progress));
        _duplicates = new DuplicateFileSession((root, minBytes, progress, cancel) =>
        {
            var reader = new FileReader();
            return new DuplicateFileScanner(reader, reader, TimeProvider.System, protectedPrefixes)
                .Scan(root, new DuplicateFileScanOptions(minBytes), cancel, progress);
        });
        var recycleMover = new RecycleBinMover(protectedPrefixes);
        CleanScope? recycleScope = null;
        if (_testSpaceRoot is not null && FileCleaner.TryCreateTestScope(_testSpaceRoot, out var validatedRecycleScope))
        {
            recycleScope = validatedRecycleScope;
        }

        // Fail closed: in real-user mode, only wire file recycling when CleanupEngine and OperationJournal initialized cleanly.
        if (_testSpaceRoot is not null || (_executeClean is not null && _journal is not null))
        {
            var recycleEngine = new UserFileRecycleEngine(new FileReader(), recycleMover, _journal, TimeProvider.System, recycleScope);
            _executeUserFileRecycle = (approval, cancel, progress) => recycleEngine.Execute(approval, cancel, progress);
        }
        else
        {
            _executeUserFileRecycle = null;
        }
        _systemCacheReader = new SystemCacheReader();
        var shortcutResolver = new ShellShortcutResolver();
        _tidyFileReader = new FileReader();
        _tidyScanner = new TidyScanner(_tidyFileReader, shortcutResolver, TimeProvider.System, protectedPrefixes);
        _defaultShortcutRoots = BuildDefaultShortcutRoots(_testSpaceRoot);
        if (_testSpaceRoot is not null || (_executeClean is not null && _journal is not null))
        {
            var tidyEngine = new TidyRecycleEngine(_tidyFileReader, recycleMover, shortcutResolver, _journal, TimeProvider.System, recycleScope);
            _executeTidyRecycle = (approval, cancel, progress) => tidyEngine.Execute(approval, cancel, progress);
        }
        else
        {
            _executeTidyRecycle = null;
        }
        _networkReader = new NetworkDiagnosticsManager();
        _hardwareReader = new HardwareReader();
        _extensionStatsAnalyzer = new ExtensionStatsAnalyzer();
        if (_testSpaceRoot is null)
        {
            _spaceSnapshotStore = new SpaceSnapshotStore(SpaceSnapshotStore.DefaultPath);
            _devEnvInspector = new DevEnvInspector();
            _bootHistorySession = new BootHistorySession(new BootTimeReader(new BootHistoryStore(BootHistoryStore.DefaultPath)));
            _appStorageSession = new AppStorageSession(new AppStorageAnalyzer());
            _thirdPartyServiceManager = new ThirdPartyServiceManager();
            _extendedSystemEstimator = new ExtendedSystemEstimator();
            _hardwareHistoryStore = new HardwareHistoryStore(HardwareHistoryStore.DefaultPath);
            _firewallReader = new FirewallAuditor();
            _defenderAdvancedReader = new DefenderAdvancedReader();
            _contextMenuExtendedManager = new ContextMenuExtendedManager();
            _zombieDetector = new ZombieUninstallerDetector();
            _winGetService = new WinGetManager();
            _winGetActionEngine = new WinGetActionEngine(_winGetService, TimeProvider.System, _journal);
            _defenderEventLogReader = new DefenderEventLogReader();
            _persistenceAuditor = new PersistenceAuditor();
            _powerDiagReader = new PowerDiagReader();
            _wifiReader = new WifiTracerouteReader();
            _peAnalyzer = new PeDependencyAnalyzer();
            _peSignatureInspector = new PeSignatureInspector();
            _fileLockFinder = new FileLockFinder();
            _fileHashVerifier = new FileHashVerifier();
            _hashReputationStore = new DpapiHashReputationStore();
            _hashReputationClient = BuildHashReputationClient(_hashReputationStore);
            var envMgr = new EnvPathManager();
            _envPathManager = envMgr;
            _userEnvPathEngine = _executeClean is not null && _journal is not null
                ? new UserEnvPathEngine(
                    envMgr,
                    raw => Environment.SetEnvironmentVariable("Path", raw, EnvironmentVariableTarget.User),
                    () => Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "",
                    UserEnvPathEngine.DefaultBackupPath,
                    TimeProvider.System,
                    _journal)
                : null;
            // Hosts snapshots must point to TrustedHostsBackupDir so they align with Helper Ops 20/21.
            _hostsEditorManager = new HostsEditorManager(
                HostsEditorManager.DefaultHostsFilePath,
                WindowsHelperBackend.TrustedHostsBackupDir);
            _engineSetupManager = new EngineSetupManager();
            _multiEngineOrchestrator = BuildMultiEngineOrchestrator(_engineSetupManager);
            _appUpdateChecker = _runtimeEnv.IsPackagedMsix ? null : new AppUpdateChecker();
            _processDetailInspector = new ProcessDetailInspector();
            _similarImageScanner = new SimilarImageScanner();
        }
        // Fail closed: only wire mutating network fixes when the session initialized cleanly with an OperationJournal.
        if (_testSpaceRoot is null && _executeClean is not null && _journal is not null)
        {
            var netRepair = new NetworkRepairManager();
            var netEngine = new NetworkFixEngine(netRepair, _journal, TimeProvider.System);
            _executeNetworkFix = netEngine.Execute;
            _hasUserProxyBackup = netRepair.HasUserProxyBackup;
        }
        else
        {
            _executeNetworkFix = null;
            _hasUserProxyBackup = null;
        }
        var rulePath = _testSpaceRoot is not null
            ? Path.Combine(_testSpaceRoot, "popup-rules.json")
            : PopupRuleStore.DefaultPath;
        var isInteractive = !_args.ContainsKey("screenshot") && _testSpaceRoot is null;
        if (isInteractive)
        {
            _popupMonitor = new PopupMonitor();
            _popupEngine = new PopupEngine(
                new PopupRuleStore(rulePath),
                _popupMonitor,
                Environment.ProcessId,
                ProcessManager.GetAncestorPids(Environment.ProcessId),
                TimeProvider.System)
            {
                BlockingEnabled = _settings.PopupBlockingEnabled,
            };
            _popupMonitor.WindowObserved += w => _popupEngine.HandleObserved(w);
            if (_settings.PopupMonitorEnabled)
            {
                _popupMonitor.Start();
            }
        }
        else
        {
            _popupEngine = new PopupEngine(
                new PopupRuleStore(rulePath),
                new NoOpPopupCloser(),
                Environment.ProcessId,
                ProcessManager.GetAncestorPids(Environment.ProcessId),
                TimeProvider.System)
            {
                BlockingEnabled = _settings.PopupBlockingEnabled,
            };
        }

        // For screenshots of a finished scan.
        if (_args.GetValueOrDefault("open") is "scan" or "preview")
        {
            _scanning = _scan.StartAsync();
        }
        else if (_args.GetValueOrDefault("open") == "spacescan")
        {
            var spaceRoots = SpaceRoots();
            if (spaceRoots.Count > 0)
            {
                _spaceScanning = _space.StartAsync(spaceRoots[0].Path);
            }
        }
        else if (_args.GetValueOrDefault("open") == "largescan")
        {
            var spaceRoots = SpaceRoots();
            if (spaceRoots.Count > 0)
            {
                var minBytes = LargeFileSession.DefaultMinBytes;
                if (_args.TryGetValue("min-mb", out var minMbText)
                    && long.TryParse(minMbText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minMb)
                    && minMb > 0)
                {
                    minBytes = minMb * 1024L * 1024L;
                }

                _largeFilesScanning = _largeFiles.StartAsync(spaceRoots[0].Path, minBytes);
            }
        }
        else if (_args.GetValueOrDefault("open") == "dupscan")
        {
            var spaceRoots = SpaceRoots();
            if (spaceRoots.Count > 0)
            {
                var minBytes = DuplicateFileSession.DefaultMinBytes;
                if (_args.TryGetValue("min-kb", out var minKbText)
                    && long.TryParse(minKbText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minKb)
                    && minKb > 0)
                {
                    minBytes = minKb * 1024L;
                }
                else if (_args.TryGetValue("min-mb", out var minMbText)
                    && long.TryParse(minMbText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minMb)
                    && minMb > 0)
                {
                    minBytes = minMb * 1024L * 1024L;
                }

                _duplicatesScanning = _duplicates.StartAsync(spaceRoots[0].Path, minBytes);
            }
        }

        ShowCurrent();
        if (isInteractive && _settings.ShowTrayIcon)
        {
            ApplyTrayVisibility(true);
        }

        if (isInteractive && _settings.DesktopMonitor.Enabled)
        {
            ApplyDesktopMonitorVisibility(true);
        }

        if (isInteractive)
        {
            StartReminderTimer();
            StartBootNotificationCheck();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;
        _reminderTimer?.Stop();
        _reminderTimer = null;
        _scan?.Cancel();
        _space?.Cancel();
        _largeFiles?.Cancel();
        _duplicates?.Cancel();
        _bootHistorySession?.Cancel();
        _appStorageSession?.Cancel();
        _popupMonitor?.Stop();
        _popupMonitor?.Dispose();
        _popupEngine?.FlushSaves();
        _trayFlyout?.Close();
        _desktopMonitor?.Close();
        _trayHost?.Dispose();
        (_hashReputationClient as IDisposable)?.Dispose();
        _hashReputationClient = null;
        (_fileHashVerifier as IDisposable)?.Dispose();
        _fileHashVerifier = null;
        _main?.Overlay.CancelAndWait(TimeSpan.FromSeconds(5));
        base.OnExit(e);
    }

    private sealed class NoOpPopupCloser : IPopupWindowCloser
    {
        public bool TryCloseWindow(nint handle, int expectedPid, string expectedExecutablePath) => false;
    }

    /// <summary>
    /// Creates a test session pinned strictly to a validated <c>--scan-root</c> directory inside
    /// the trusted temp folder carrying <c>.openpcmanager-test-root</c>.
    /// </summary>
    private (ScanSession, Func<string, PlanFileResult>,
        Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>?,
        OperationJournal?, QuarantineStore?, Risk, bool) CreateTestScanSession(CleanScope scope)
    {
        var root = scope.AllowedRoot;
        Func<string, string?> folder = token => token.ToUpperInvariant() switch
        {
            "%LOCALAPPDATA%" => Path.Combine(root, "local"),
            "%APPDATA%" => Path.Combine(root, "roaming"),
            "%USERPROFILE%" => Path.Combine(root, "profile"),
            _ => null,
        };
        var store = new SnapshotStore(Path.Combine(root, "scans"), TimeProvider.System, folder);
        try
        {
            store.Prune();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        var user = WindowsIdentity.GetCurrent().User?.Value ?? "unknown";
        var session = BuildScanSession(folder, store, user);
        var cleaner = new FileCleaner();
        var journal = cleaner.CreateOperationJournal(Path.Combine(root, "journal"), scope);
        var quarantine = cleaner.CreateQuarantineStore(Path.Combine(root, "quarantine"), TimeProvider.System, scope);
        try
        {
            quarantine.PurgeExpired();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        var engine = new CleanupEngine(cleaner, folder, journal, quarantine, scope, TimeProvider.System, Risk.Review);
        Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary> executeClean =
            (approval, progress, cancel) => engine.Execute(approval, _activeRules.Rules, cancel, progress);

        return (session, path => PlanFile.Open(path, store, _activeRules.Rules, user), executeClean, journal, quarantine, Risk.Review, true);
    }

    /// <summary>
    /// Creates the alpha 1 real-user session. Real deletion is restricted to <see cref="Risk.Low"/>
    /// rules only; fails closed to read-only preview if the user profile paths are unsafe.
    /// </summary>
    private (ScanSession, Func<string, PlanFileResult>,
        Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>?,
        OperationJournal?, QuarantineStore?, Risk, bool) CreateRealScanSession()
    {
        var store = new SnapshotStore(SnapshotStore.DefaultFolder, TimeProvider.System, FileReader.KnownFolder);
        try
        {
            store.Prune();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        var user = WindowsIdentity.GetCurrent().User?.Value ?? "unknown";
        var session = BuildScanSession(FileReader.KnownFolder, store, user);

        try
        {
            var lowRiskRules = _activeRules.Rules.Where(r => r.Risk == Risk.Low).ToList();
            var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "openPCManager");
            var journalDir = Path.Combine(appData, "journal");
            var quarantineDir = Path.Combine(appData, "quarantine");
            var startupBackupsDir = Path.Combine(appData, "startup-backups");
            var leftoverBackupsDir = Path.Combine(appData, "leftover-backups");
            var hardeningBackupsDir = Path.Combine(appData, "hardening-backups");
            var contextMenuBackupsDir = Path.Combine(appData, "contextmenu-backups");
            var scope = FileCleaner.CreateRealUserScope(lowRiskRules, journalDir, quarantineDir, startupBackupsDir: startupBackupsDir, leftoverBackupsDir: leftoverBackupsDir,
                hardeningBackupsDir: hardeningBackupsDir, contextMenuBackupsDir: contextMenuBackupsDir);
            var cleaner = new FileCleaner();
            var journal = cleaner.CreateOperationJournal(journalDir, scope);
            var quarantine = cleaner.CreateQuarantineStore(quarantineDir, TimeProvider.System, scope);
            var startupBackups = cleaner.CreateStartupBackupStore(startupBackupsDir, scope);
            var leftoverBackups = cleaner.CreateLeftoverBackupStore(leftoverBackupsDir, TimeProvider.System, scope);
            var hardeningBackups = cleaner.CreateHardeningBackupStore(hardeningBackupsDir, scope);
            var contextMenuBackups = cleaner.CreateContextMenuBackupStore(contextMenuBackupsDir, scope);
            try { leftoverBackups.PurgeExpired(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var processManager = new ProcessManager();
            _processManager = processManager;
            var boostEngine = new BoostEngine(processManager, Environment.ProcessId, ProcessManager.GetAncestorPids(Environment.ProcessId), TimeProvider.System);
            var startupManager = new StartupManager();
            var startupEngine = new StartupEngine(startupManager, startupManager, startupBackups, TimeProvider.System);
            var appManager = new InstalledAppManager();
            var uninstallEngine = new UninstallEngine(
                appManager, appManager, RuntimeEnvironmentDetector.IsCurrentProcessElevated,
                File.Exists, Environment.ExpandEnvironmentVariables, Environment.SystemDirectory, TimeProvider.System);
            var leftoverManager = new LeftoverManager();
            var leftoverEngine = new LeftoverEngine(leftoverManager, leftoverManager, leftoverBackups, TimeProvider.System);
            var hardeningManager = new HardeningManager();
            var hardeningEngine = new HardeningEngine(hardeningManager, hardeningBackups, TimeProvider.System);
            var contextMenuManager = new ContextMenuManager();
            var contextMenuEngine = new ContextMenuEngine(contextMenuManager, contextMenuBackups, TimeProvider.System);
            _processReader = processManager;
            _executeProcessClose = (approval, groups, cancel, progress) => boostEngine.Execute(approval, groups, cancel, progress);
            _startupReader = startupManager;
            _executeStartup = (approval, cancel) => startupEngine.Execute(approval, cancel);
            _readPuaBackup = WindowsHelperBackend.TryReadTrustedPuaBackup;
            _readStartupBackup = WindowsHelperBackend.TryReadTrustedStartupBackup;
            _installedAppReader = appManager;
            _executeUninstall = (approval, cancel) => uninstallEngine.Execute(approval, cancel);
            _leftoverReader = leftoverManager;
            _executeLeftoverRemove = (approval, cancel) => leftoverEngine.RemoveApproved(approval, cancel);
            _executeLeftoverRestore = (approval, cancel) => leftoverEngine.RestoreApproved(approval, cancel);
            _loadLeftoverBackups = () => leftoverBackups.LoadAll(out _);
            _loadAdminLeftoverBackups = WindowsHelperBackend.TryReadTrustedLeftoverBackups;
            _defenderScanner = new DefenderScanner();
            _hardeningReader = hardeningManager;
            _executeUserHardening = hardeningEngine.ExecuteUserChange;
            _hasUserHardeningBackup = id => hardeningBackups.Load(id) is not null;
            _hasMachineHardeningBackup = id => WindowsHelperBackend.TryReadTrustedHardeningBackup(id) is not null;
            _contextMenuReader = contextMenuManager;
            _executeUserContextMenu = contextMenuEngine.ExecuteUserChange;
            _hasUserContextMenuBackup = contextMenuBackups.HasBackup;
            _hasMachineContextMenuBackup = id => WindowsHelperBackend.TryReadTrustedContextMenuBackup(id) is not null;
            _listUserContextMenuBackups = contextMenuBackups.ListBackupIds;
            _listMachineContextMenuBackups = WindowsHelperBackend.TryListTrustedContextMenuBackupIds;
            _uninstallDiffEngine = new UninstallDiffEngine(
                appManager, leftoverManager, contextMenuManager, startupManager,
                new FileReader(), FileCleaner.HasReparsePointOnPath, TimeProvider.System);
            if (_runtimeEnv.IsInstalledBuild && _runtimeEnv.HelperPath is { } helperPath)
            {
                var helperClient = new HelperClient(helperPath);
                var helperEngine = new HelperEngine(helperClient, puaBackups: null, startupBackups, TimeProvider.System);
                _executePua = (approval, observedMode, cancel) => helperEngine.ExecutePuaChange(approval, observedMode, cancel);
                _executeMachineStartup = (approval, entry, cancel) => helperEngine.ExecuteMachineStartupChange(
                    approval,
                    entry,
                    (source, name) => (startupManager.TryReadMachineApprovedBytes(source, name, out var bytes), bytes),
                    taskPath => (startupManager.TryReadTaskEnabled(taskPath, out var enabled), enabled),
                    cancel);
                _executeMachineLeftover = (approval, cancel) => helperEngine.ExecuteLeftoverHelper(approval, cancel);
                _executeMachineHardening = (approval, cancel) => helperEngine.ExecuteHardeningHelper(approval, cancel);
                _executeMachineContextMenu = (approval, cancel) => helperEngine.ExecuteContextMenuHelper(approval, cancel);
                _executeStorageReliability = (approval, cancel) => helperEngine.ExecuteStorageReliabilityHelper(approval, cancel);
                _executeSystemCacheClean = (approval, cancel) => helperEngine.ExecuteSystemCacheClean(approval, cancel);
                _executeThirdPartyService = (approval, cancel) => helperEngine.ExecuteThirdPartyServiceHelper(approval, cancel);
                _executeRepairAction = (approval, cancel) => helperEngine.ExecuteRepairActionHelper(approval, cancel);
                _executeMachineEnvPath = (approval, cancel) => helperEngine.ExecuteMachineEnvPathHelper(approval, cancel);
                _executeHosts = (approval, cancel) => helperEngine.ExecuteHostsHelper(approval, cancel);
                _executeDefenderPolicy = (approval, cancel) => helperEngine.ExecuteDefenderPolicyHelper(approval, cancel);
                _loadMachineEnvBackups = WindowsHelperBackend.TryReadTrustedMachineEnvPathBackups;
            }
            try
            {
                quarantine.PurgeExpired();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            var engine = new CleanupEngine(cleaner, FileReader.KnownFolder, journal, quarantine, scope, TimeProvider.System, Risk.Low);
            Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary> executeClean =
                (approval, progress, cancel) =>
                {
                    var userExclusions = new CleanupExclusionStore(CleanupExclusionStore.DefaultPath).Load();
                    return engine.Execute(approval, _activeRules.Rules, cancel, progress, userExclusions);
                };

            return (session, path => PlanFile.Open(path, store, _activeRules.Rules, user), executeClean, journal, quarantine, Risk.Low, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Fail closed: reset all mutating executors so a half-initialized session stays read-only.
            _processReader = null;
            _executeProcessClose = null;
            _startupReader = null;
            _executeStartup = null;
            _readPuaBackup = null;
            _executePua = null;
            _executeMachineStartup = null;
            _readStartupBackup = null;
            _installedAppReader = null;
            _executeUninstall = null;
            _leftoverReader = null;
            _executeLeftoverRemove = null;
            _executeLeftoverRestore = null;
            _loadLeftoverBackups = null;
            _executeMachineLeftover = null;
            _loadAdminLeftoverBackups = null;
            _defenderScanner = null;
            _hardeningReader = null;
            _executeUserHardening = null;
            _executeMachineHardening = null;
            _hasUserHardeningBackup = null;
            _hasMachineHardeningBackup = null;
            _contextMenuReader = null;
            _executeUserContextMenu = null;
            _executeMachineContextMenu = null;
            _hasUserContextMenuBackup = null;
            _hasMachineContextMenuBackup = null;
            _listUserContextMenuBackups = null;
            _listMachineContextMenuBackups = null;
            _uninstallDiffEngine = null;
            _executeUserFileRecycle = null;
            _executeNetworkFix = null;
            _hasUserProxyBackup = null;
            _executeStorageReliability = null;
            _executeSystemCacheClean = null;
            _executeThirdPartyService = null;
            _executeRepairAction = null;
            _executeMachineEnvPath = null;
            _executeHosts = null;
            _executeDefenderPolicy = null;
            _loadMachineEnvBackups = null;
            _processManager = null;
            _executeTidyRecycle = null;
            _runtimeEnv = new AppRuntimeEnvironment(false, false, null);
            return (session, path => PlanFile.Open(path, store, _activeRules.Rules, user), null, null, null, Risk.Low, false);
        }
    }

    private ScanSession BuildScanSession(Func<string, string?> folder, SnapshotStore store, string user) =>
        new((progress, cancel) =>
        {
            var active = _activeRules;
            IReadOnlyList<CleanupExclusionEntry>? userExclusions = null;
            if (!_isTestRoot)
            {
                userExclusions = new CleanupExclusionStore(CleanupExclusionStore.DefaultPath).Load();
            }

            var snapshot = new Scanner(new FileReader(), folder, TimeProvider.System)
                .Scan(active.Rules, user, active.RulesVersion, cancel, progress, userExclusions);
            try
            {
                store.Save(snapshot);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return snapshot with { Unsaved = true };
            }

            return snapshot;
        });

    private bool IsRulePackBusy() =>
        _scan.Phase == ScanPhase.Scanning || (_main?.Overlay.IsRunning ?? false);

    private string? PickRulePackFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "OpenPCManager Rule Pack (*.opcm-rules.json;*.json)|*.opcm-rules.json;*.json",
            CheckFileExists = true,
            DereferenceLinks = false,
        };
        return dialog.ShowDialog(_window) == true ? dialog.FileName : null;
    }

    private (RulePackStatus Status, ActiveRuleSet Active) ImportRulePack(string sourcePath)
    {
        if (IsRulePackBusy())
        {
            return (RulePackStatus.Busy, _activeRules);
        }

        var (status, next) = _rulePackStore.ImportFile(sourcePath);
        if (status == RulePackStatus.Ok)
        {
            _lastRulePackMessage = next.ActivePack is { } pack
                ? Loc.Format("RulePackMsg_Ok", pack.RulesVersion, pack.Revision)
                : null;
            ApplyActiveRuleSet(next);
        }

        return (status, _activeRules);
    }

    private async Task<(RulePackStatus Status, ActiveRuleSet Active)> CheckRuleUpdatesAsync(bool allowOnline, CancellationToken cancel)
    {
        if (IsRulePackBusy())
        {
            return (RulePackStatus.Busy, _activeRules);
        }

        var (status, next) = await _rulePackStore.CheckOnlineAsync(allowOnline, cancel: cancel);
        if (status == RulePackStatus.Ok)
        {
            // Re-check busy after awaiting network I/O so we never swap engines mid-scan or mid-clean.
            if (IsRulePackBusy())
            {
                return (RulePackStatus.Busy, _activeRules);
            }

            _lastRulePackMessage = next.ActivePack is { } pack
                ? Loc.Format("RulePackMsg_Ok", pack.RulesVersion, pack.Revision)
                : null;
            ApplyActiveRuleSet(next);
        }

        return (status, _activeRules);
    }

    private (RulePackStatus Status, ActiveRuleSet Active) ResetRulePack()
    {
        if (IsRulePackBusy())
        {
            return (RulePackStatus.Busy, _activeRules);
        }

        var next = _rulePackStore.ResetToBuiltIn();
        var status = next.FallbackStatus == RulePackStatus.IoError ? RulePackStatus.IoError : RulePackStatus.BuiltIn;
        _lastRulePackMessage = Loc.Get("RulePackMsg_" + status);
        ApplyActiveRuleSet(next);
        return (status, _activeRules);
    }

    private void ApplyActiveRuleSet(ActiveRuleSet next)
    {
        _activeRules = next;
        // Rebuild CleanScope & CleanupEngine in real-user mode so newly verified low-risk rules match scope.
        if (_testSpaceRoot is null && _executeClean is not null)
        {
            try
            {
                var lowRiskRules = _activeRules.Rules.Where(r => r.Risk == Risk.Low).ToList();
                var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "openPCManager");
                var journalDir = Path.Combine(appData, "journal");
                var quarantineDir = Path.Combine(appData, "quarantine");
                var startupBackupsDir = Path.Combine(appData, "startup-backups");
                var leftoverBackupsDir = Path.Combine(appData, "leftover-backups");
                var hardeningBackupsDir = Path.Combine(appData, "hardening-backups");
                var contextMenuBackupsDir = Path.Combine(appData, "contextmenu-backups");
                var scope = FileCleaner.CreateRealUserScope(lowRiskRules, journalDir, quarantineDir,
                    startupBackupsDir: startupBackupsDir, leftoverBackupsDir: leftoverBackupsDir,
                    hardeningBackupsDir: hardeningBackupsDir, contextMenuBackupsDir: contextMenuBackupsDir);
                var cleaner = new FileCleaner();
                var journal = cleaner.CreateOperationJournal(journalDir, scope);
                var quarantine = cleaner.CreateQuarantineStore(quarantineDir, TimeProvider.System, scope);
                var engine = new CleanupEngine(cleaner, FileReader.KnownFolder, journal, quarantine, scope, TimeProvider.System, Risk.Low);
                _journal = journal;
                _quarantine = quarantine;
                _executeClean = (approval, progress, cancel) => engine.Execute(approval, _activeRules.Rules, cancel, progress);
                Rebuild();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _executeClean = null;
                _executeUserFileRecycle = null;
                Rebuild();
            }
        }
    }

    /// <summary>Builds a fresh window so language, theme and interface changes apply everywhere.</summary>
    private void ShowCurrent()
    {
        Loc.Apply(_settings.Language);
        var dark = _settings.Theme == AppTheme.Dark
            || (_settings.Theme == AppTheme.System
                && ApplicationThemeManager.GetSystemTheme() is SystemTheme.Dark or SystemTheme.CapturedMotion or SystemTheme.Glow);
        var highContrast = SystemParameters.HighContrast;
        var activeStyle = ThemeStyleRegistry.Resolve(
            _settings.ThemeStyle,
            _isTestRoot ? null : ThemeStyleRegistry.DefaultExternalThemesDirectory);
        var themeOrContrastChanged = _appliedDark != dark
            || _appliedHighContrast != highContrast
            || !string.Equals(_appliedThemeStyle, activeStyle.Id, StringComparison.Ordinal);
        if (themeOrContrastChanged)
        {
            OpenPCManager.App.Controls.SkyScene.ClearCache();
            OpenPCManager.App.Controls.FadePicture.ClearCache();
            Palette.Apply(Resources, dark, highContrast, activeStyle);
            ApplicationThemeManager.Apply(dark ? ApplicationTheme.Dark : ApplicationTheme.Light, Wpf.Ui.Controls.WindowBackdropType.None, updateAccent: false);
            ApplicationAccentColorManager.Apply(Palette.Brand(dark), dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
            _appliedDark = dark;
            _appliedHighContrast = highContrast;
            _appliedThemeStyle = activeStyle.Id;
        }
        else if (highContrast)
        {
            Palette.Apply(Resources, dark, highContrast: true, activeStyle);
        }
        ApplyEffects(dark);

        Window next;
        var canReuseMainWindow = _window is MainWindow existingMain
            && existingMain.IsLoaded
            && _settings.Shell is not null
            && _languageInitialized
            && !themeOrContrastChanged
            && string.Equals(_appliedLanguage, _settings.Language, StringComparison.Ordinal)
            && _args.GetValueOrDefault("open") != "tray"
            && _args.GetValueOrDefault("open") != "monitor";

        if (canReuseMainWindow && _window is MainWindow reuseWindow)
        {
            _main?.Detach();
            _main = NewMain(_settings, _page);
            reuseWindow.DataContext = _main;
            next = reuseWindow;
        }
        else if (_args.GetValueOrDefault("open") == "tray" && _args.ContainsKey("screenshot"))
        {
            _main?.Detach();
            _main = NewMain(_settings, _page);
            var trayVm = new TrayViewModel(
                new SystemMeter(),
                () => _main.Snapshot,
                () => (_settings.PopupMonitorEnabled, _popupEngine.TotalRecordedCount, _popupEngine.TotalBlockedCount),
                _ => { },
                () => { },
                () => { },
                () => _settings.DesktopMonitor.Enabled,
                () => { },
                getLastBootText: () => Loc.Format("Tray_LastBoot", "20.5 s"),
                openBootTrend: () => { });
            var flyout = new TrayFlyoutWindow(trayVm) { StayOpenForScreenshot = true };
            next = flyout;
        }
        else if (_args.GetValueOrDefault("open") == "monitor" && _args.ContainsKey("screenshot"))
        {
            if (_args.TryGetValue("mode", out var modeArg)
                && Enum.TryParse<DesktopMonitorMode>(modeArg, ignoreCase: true, out var parsedMode))
            {
                _settings.DesktopMonitor.Mode = parsedMode;
            }

            var strip = new DesktopMonitorWindow(
                new SystemMeter(),
                _settings.DesktopMonitor,
                () => { },
                () => { })
            {
                StayOpenForScreenshot = true,
            };
            next = strip;
        }
        else if (_settings.Shell is null)
        {
            next = new ChooseShellWindow(NewMain, choice =>
            {
                _settings.Shell = choice;
                Rebuild();
            });
        }
        else
        {
            if (_main is null)
            {
                _main = NewMain(_settings, _page);
            }
            else if (_window is not null)
            {
                _main.Detach();
                _main = NewMain(_settings, _page);
            }

            next = new MainWindow
            {
                DataContext = _main,
                ShouldMinimizeToTray = () => !_isRebuilding && !_isExiting && _settings.ShowTrayIcon && _settings.MinimizeToTray,
                OnMinimizeToTray = BeginMinimizeToTray,
            };
        }

        if (_args.TryGetValue("size", out var size) && size.Split('x') is [var w, var h]
            && next is not TrayFlyoutWindow
            && next is not DesktopMonitorWindow
            && double.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out var width)
            && double.TryParse(h, NumberStyles.Float, CultureInfo.InvariantCulture, out var height)
            && double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0)
        {
            (next.Width, next.Height) = (width, height);
        }

        // Small or strongly scaled screens: never open larger than the desktop.
        var area = SystemParameters.WorkArea.Size;
        if (_args.TryGetValue("workarea", out var pretend) && pretend.Split('x') is [var areaWidth, var areaHeight]
            && double.TryParse(areaWidth, NumberStyles.Float, CultureInfo.InvariantCulture, out var aw)
            && double.TryParse(areaHeight, NumberStyles.Float, CultureInfo.InvariantCulture, out var ah)
            && double.IsFinite(aw) && double.IsFinite(ah) && aw > 0 && ah > 0)
        {
            area = new Size(aw, ah);
        }

        var (fitted, floor) = WindowFit.Fit(new Size(next.Width, next.Height), new Size(next.MinWidth, next.MinHeight), area);
        if (next is not TrayFlyoutWindow && next is not DesktopMonitorWindow && !ReferenceEquals(_window, next))
        {
            (next.MinWidth, next.MinHeight) = (floor.Width, floor.Height);
            (next.Width, next.Height) = (fitted.Width, fitted.Height);
        }

        if (_window is { IsLoaded: true } old && !ReferenceEquals(old, next))
        {
            next.WindowStartupLocation = WindowStartupLocation.Manual;
            next.Left = WindowFit.Position(old.Left + (old.ActualWidth - next.Width) / 2, next.Width,
                SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenWidth);
            next.Top = WindowFit.Position(old.Top + (old.ActualHeight - next.Height) / 2, next.Height,
                SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenHeight);
        }

        // Screenshot helpers for pages that only appear after an action.
        if (_main is not null && _args.TryGetValue("open", out var open))
        {
            if (open == "palette")
            {
                _main.Palette.OpenCommand.Execute(null);
                _main.Palette.Query = _args.GetValueOrDefault("query", "");
            }
            else if (open == "result")
            {
                _main.Overlay.PreviewResult(Planner.Build(SampleCatalog.Candidates));
            }
            else if (open == "confirm")
            {
                _main.Overlay.Request(Planner.Build(SampleCatalog.Candidates));
            }
            else if (open == "netprobe")
            {
                _main.Network.SelectTabCommand.Execute(NetworkTab.Probe);
            }
            else if (open == "netconn")
            {
                _main.Network.SelectTabCommand.Execute(NetworkTab.Connections);
            }
            else if (open == "hwstorage")
            {
                _main.Hardware.SelectTabCommand.Execute(HardwareTab.Storage);
            }
            else if (open == "hwbattery")
            {
                _main.Hardware.SelectTabCommand.Execute(HardwareTab.Battery);
            }
            else if (open == "tidylnk")
            {
                _main.Tidy.SelectTabCommand.Execute(TidyTab.BrokenShortcuts);
            }
            else if (open == "defadv" || open == "sec-policy")
            {
                _main.Cockpit.SelectTabCommand.Execute(CockpitTab.Policy);
            }
            else if (open == "defadv-asr")
            {
                _main.Cockpit.SelectTabCommand.Execute(CockpitTab.Policy);
                _main.Cockpit.DefenderAdvanced.SelectTabCommand.Execute(DefenderAdvancedTab.AsrRules);
            }
            else if (open == "sec-hardening")
            {
                _main.Cockpit.SelectTabCommand.Execute(CockpitTab.Hardening);
            }
            else if (open == "sec-protection")
            {
                _main.Cockpit.SelectTabCommand.Execute(CockpitTab.Protection);
            }
            else if (open == "sec-baseline")
            {
                _main.Cockpit.SelectTabCommand.Execute(CockpitTab.Baseline);
            }
            else if (open == "sec-scan")
            {
                _main.Cockpit.SelectTabCommand.Execute(CockpitTab.Scan);
            }
            else if (open == "sec-audit")
            {
                _main.Cockpit.SelectTabCommand.Execute(CockpitTab.Audit);
            }
            else if (open == "runtimes")
            {
                _main.Uninstall.SelectTabCommand.Execute(UninstallTab.Runtimes);
            }
            else if (open == "hosts")
            {
                _main.Toolbox.SelectTabCommand.Execute(ToolboxTab.Hosts);
            }
            else if (open == "simimg")
            {
                _main.Space.SelectTabCommand.Execute(SpaceTab.SimilarImages);
            }
            else if (open == "boot" && _bootHistorySession is not null)
            {
                _main.Startup.OpenBootTrend();
                if (_args.ContainsKey("screenshot"))
                {
                    _bootLoading = _bootHistorySession.RefreshAsync();
                }
            }
            else if (open == "appstorage")
            {
                _main.Space.OpenAppStorageTab();
                if (_args.ContainsKey("screenshot") && _appStorageSession is not null)
                {
                    _appStorageScanning = _appStorageSession.StartAsync();
                }
            }
        }

        if (_main is not null && _args.ContainsKey("screenshot"))
        {
            if (_page == Page.Network)
            {
                _main.Network.EnsureLoaded();
            }
            else if (_page == Page.Hardware)
            {
                _main.Hardware.EnsureLoaded();
            }
            else if (_page == Page.SystemClean)
            {
                _main.SystemClean.EnsureLoaded();
            }
        }

        // --plan opens a pcctl plan file once, as the button on the plans page does.
        if (_main is not null && _args.Remove("plan", out var planFile))
        {
            _main.NavigateCommand.Execute(Page.Plans);
            _opening = _main.Plans.OpenFileAsync(planFile);
        }

        if (_main is not null && _args.TryGetValue("step", out var step)
            && int.TryParse(step, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stepIndex)
            && stepIndex >= 0)
        {
            _main.Wizard.Step = stepIndex;
        }

        // Screenshots render off screen, so taking a batch does not interrupt whoever is at the PC.
        if (_args.ContainsKey("screenshot"))
        {
            next.WindowStartupLocation = WindowStartupLocation.Manual;
            (next.Left, next.Top) = (-32000, -32000);
            (next.ShowActivated, next.ShowInTaskbar) = (false, false);
        }

        var previous = _window;
        var reused = ReferenceEquals(previous, next);
        _window = next;
        _appliedLanguage = _settings.Language;
        _languageInitialized = true;
        if (!reused && next is MainWindow)
        {
            next.Closed += (_, _) =>
            {
                if (_isRebuilding)
                {
                    return;
                }

                if (ReferenceEquals(_window, next))
                {
                    _window = null;
                }

                if (_isHidingToTray)
                {
                    _isHidingToTray = false;
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, MemoryTrimmer.TrimForBackground);
                    return;
                }

                if (!_isExiting)
                {
                    _trayFlyout?.Close();
                    _desktopMonitor?.Close();
                    _trayFlyout = null;
                    _trayVm = null;
                    _trayHost?.Dispose();
                    _trayHost = null;
                    Shutdown();
                }
            };
        }

        // Rebuild closes cached tray flyout so language and theme changes apply to it.
        if (_trayFlyout is not null && !_args.ContainsKey("screenshot"))
        {
            _trayFlyout.Close();
            _trayFlyout = null;
            _trayVm = null;
        }

        if (!reused)
        {
            next.Show();
            _isRebuilding = true;
            if (previous is not null)
            {
                previous.Close();
                previous.Content = null;
                previous.DataContext = null;
            }

            _isRebuilding = false;
        }
        _trayHost?.UpdateMenuTexts();
        _trayHost?.UpdateTooltip(Loc.Get("AppName"));

        if (_args.TryGetValue("screenshot", out var target))
        {
            next.ContentRendered += async (_, _) =>
            {
                if (_opening is not null)
                {
                    await _opening;
                }

                if (_scanning is not null)
                {
                    await _scanning;
                    if (_args.GetValueOrDefault("open") == "preview")
                    {
                        _main?.Workbench.PreviewCommand.Execute(null);
                    }
                }

                if (_spaceScanning is not null)
                {
                    await _spaceScanning;
                }

                if (_largeFilesScanning is not null)
                {
                    _main?.Space.SelectTabCommand.Execute(SpaceTab.LargeFiles);
                    await _largeFilesScanning;
                }

                if (_bootLoading is not null)
                {
                    await _bootLoading;
                }

                if (_appStorageScanning is not null)
                {
                    await _appStorageScanning;
                }

                if (_duplicatesScanning is not null)
                {
                    _main?.Space.SelectTabCommand.Execute(SpaceTab.Duplicates);
                    await _duplicatesScanning;
                }

                _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                {
                    SaveScreenshot(next, target);
                    Shutdown();
                });
            };
        }
    }

    private MainViewModel NewMain(AppSettings settings, Page page) =>
        new(HealthSnapshot.Sample, settings, Rebuild, page, new SecurityReader(), new SystemMeter(), _scan, _openPlan, _executeClean, _journal, _quarantine, _maxExecutableRisk, _isTestRoot,
            _processReader, _executeProcessClose, ProcessManager.GetAncestorPids, _startupReader, _executeStartup,
            _runtimeEnv, _readPuaBackup, _executePua, _executeMachineStartup, _readStartupBackup,
            _installedAppReader, _executeUninstall, _leftoverReader, _executeLeftoverRemove, _executeLeftoverRestore, _loadLeftoverBackups,
            _executeMachineLeftover, _loadAdminLeftoverBackups,
            _space, SpaceRoots(), _testSpaceRoot is null ? PickSpaceFolder : null, RevealInExplorer,
            _popupEngine, _popupMonitor, ApplyTrayVisibility, SaveSettingsQuietly, ApplyDesktopMonitorVisibility,
            _defenderScanner, _testSpaceRoot is null ? PickSpaceFolder : null,
            _hardeningReader, _executeUserHardening, _executeMachineHardening, _hasUserHardeningBackup, _hasMachineHardeningBackup,
            _contextMenuReader, _executeUserContextMenu, _executeMachineContextMenu, _hasUserContextMenuBackup, _hasMachineContextMenuBackup,
            _uninstallDiffEngine, _listUserContextMenuBackups, _listMachineContextMenuBackups,
            _largeFiles, _executeUserFileRecycle, RevealFileInExplorer, _duplicates,
            () => _activeRules, PickRulePackFile, ImportRulePack, CheckRuleUpdatesAsync, ResetRulePack,
            _lastRulePackMessage,
            _networkReader, _executeNetworkFix, _hasUserProxyBackup, OpenHostsFolder,
            _hardwareReader, _executeStorageReliability,
            _systemCacheReader, _executeSystemCacheClean,
            _tidyScanner, _tidyFileReader, _executeTidyRecycle,
            _defaultShortcutRoots, _testSpaceRoot is null ? PickSpaceFolder : null,
            _testSpaceRoot is not null ? _testSpaceRoot : null,
            _testSpaceRoot is null ? _thirdPartyServiceManager : null,
            _executeThirdPartyService,
            _testSpaceRoot is null ? _extendedSystemEstimator : null,
            _testSpaceRoot is null ? _hardwareHistoryStore : null,
            _testSpaceRoot is null ? _firewallReader : null,
            _testSpaceRoot is null ? _defenderAdvancedReader : null,
            _testSpaceRoot is null ? _contextMenuExtendedManager : null,
            _testSpaceRoot is null ? PickWindowAfterDelayAsync : null,
            _testSpaceRoot is null ? _zombieDetector : null,
            _testSpaceRoot is null ? _winGetService : null,
            _testSpaceRoot is null ? _defenderEventLogReader : null,
            _testSpaceRoot is null ? _persistenceAuditor : null,
            _testSpaceRoot is null ? _powerDiagReader : null,
            _testSpaceRoot is null ? _wifiReader : null,
            _executeRepairAction,
            _testSpaceRoot is null ? _peAnalyzer : null,
            _testSpaceRoot is null ? _peSignatureInspector : null,
            _testSpaceRoot is null ? _fileLockFinder : null,
            _testSpaceRoot is null ? _fileHashVerifier : null,
            _testSpaceRoot is null ? _hashReputationClient : null,
            _testSpaceRoot is null ? _envPathManager : null,
            _testSpaceRoot is null ? PickLocalFile : null,
            _testSpaceRoot is null ? _engineSetupManager : null,
            _testSpaceRoot is null ? _multiEngineOrchestrator : null,
            _testSpaceRoot is null ? _appUpdateChecker : null,
            _executeDefenderPolicy,
            _testSpaceRoot is null ? _processDetailInspector : null,
            _testSpaceRoot is null ? _similarImageScanner : null,
            _extensionStatsAnalyzer,
            _processManager is not null ? _processManager.IsCurrentUserProcess : null,
            _testSpaceRoot is null ? ProcessManager.GetAncestorPids(Environment.ProcessId) : null,
            _processManager is not null ? _processManager.TryGetProcessStartTimeUtc : null,
            _testSpaceRoot is null ? _winGetActionEngine : null,
            CopyTextToClipboard,
            OpenOfficialRuntimeUrl,
            _executeMachineEnvPath,
            _executeHosts,
            _testSpaceRoot is null ? _userEnvPathEngine : null,
            _loadMachineEnvBackups,
            _testSpaceRoot is null ? _hostsEditorManager : null,
            _testSpaceRoot is null ? _hashReputationStore : null,
            _testSpaceRoot is null ? RefreshHashReputationClient : null,
            _testSpaceRoot is null ? _spaceSnapshotStore : null,
            _testSpaceRoot is null ? _devEnvInspector : null,
            _testSpaceRoot is null ? _bootHistorySession : null,
            _testSpaceRoot is null ? _appStorageSession : null,
            _testSpaceRoot is null ? AppStorageAnalyzer.IsSafeToRevealDirectory : null,
            onDesktopMonitorModeChanged: _ => _desktopMonitor?.ApplySettings());

    private static HashReputationClient BuildHashReputationClient(IHashReputationConfigStore store)
    {
        var creds = store.LoadCredentials();
        return creds.Enabled && creds.EndpointBaseUri is not null
            ? new HashReputationClient(creds.EndpointBaseUri, creds.ApiKey, creds.ProviderName ?? "HashOnlyLookup")
            : new HashReputationClient();
    }

    private IHashReputationClient RefreshHashReputationClient(IHashReputationConfigStore store)
    {
        var next = BuildHashReputationClient(store);
        var prev = _hashReputationClient;
        _hashReputationClient = next;
        prev?.Dispose();
        return next;
    }

    private static void CopyTextToClipboard(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception)
        {
        }
    }

    private static void OpenOfficialRuntimeUrl(string url)
    {
        if (!RuntimeCatalogViewModel.IsAllowedOfficialUrl(url) && !MainViewModel.IsAllowedProjectUrl(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
        }
    }

    private MultiEngineScanOrchestrator BuildMultiEngineOrchestrator(IEngineSetupManager setup)
    {
        return new MultiEngineScanOrchestrator(
        [
            new DefenderEngineAdapter(_defenderScanner),
            new LokiRsEngineAdapter(setupManager: setup),
            new SylvodeSdEngineAdapter(setupManager: setup),
            new ClamAvEngineAdapter(setupManager: setup),
            new YaraXEngineAdapter(setupManager: setup, rulesPathProvider: () => _settings.YaraXRulesPath),
            new PeHeuristicEngineAdapter(),
        ]);
    }

    private static string? PickLocalFile(string filter)
    {
        var dialog = new OpenFileDialog
        {
            Filter = filter,
            Multiselect = false,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        var selected = dialog.FileName;
        if (string.IsNullOrWhiteSpace(selected)
            || selected.StartsWith(@"\\", StringComparison.Ordinal)
            || selected.StartsWith("//", StringComparison.Ordinal)
            || !File.Exists(selected))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(selected);
        return Uri.TryCreate(fullPath, UriKind.Absolute, out var uri) && uri.IsUnc ? null : fullPath;
    }

    private static async Task<(PickedWindowInfo? Info, WindowPickerDecision? Decision)> PickWindowAfterDelayAsync(CancellationToken cancel)
    {
        await Task.Delay(TimeSpan.FromSeconds(3), cancel);
        if (!TryGetCursorPos(out var pt))
        {
            return (null, null);
        }

        var picker = new WindowPickerService(Environment.ProcessId, ProcessManager.GetAncestorPids(Environment.ProcessId));
        var result = picker.PickAtScreenPoint(pt.X, pt.Y);
        return (result.Window, result.Decision);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    private static bool TryGetCursorPos(out NativePoint point) => GetCursorPos(out point);

    private static IReadOnlyList<string> BuildDefaultShortcutRoots(string? testRoot)
    {
        if (testRoot is not null)
        {
            return [testRoot];
        }

        var list = new List<string>();
        foreach (var folder in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        })
        {
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            {
                list.Add(folder);
            }
        }

        return list;
    }

    private void StartReminderTimer()
    {
        _reminderTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(30),
        };
        _reminderTimer.Tick += (_, _) =>
        {
            if (!_reminderInitialCheckDone && _reminderTimer is not null)
            {
                _reminderInitialCheckDone = true;
                _reminderTimer.Interval = TimeSpan.FromHours(6);
            }

            CheckCleanupReminder();
        };
        _reminderTimer.Start();
    }

    private void CheckCleanupReminder()
    {
        if (_isExiting || _trayHost is null || !_settings.CleanupReminderEnabled || !_settings.ShowTrayIcon)
        {
            return;
        }

        long? freeBytes = null;
        try
        {
            var sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
            if (!string.IsNullOrEmpty(sysRoot))
            {
                freeBytes = new DriveInfo(sysRoot).AvailableFreeSpace;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        var lastScan = _scan?.Snapshot?.StartedAt;
        var decision = CleanupReminderEvaluator.Evaluate(_settings, freeBytes, lastScan, DateTimeOffset.UtcNow);
        if (!decision.ShouldNotify)
        {
            return;
        }

        Loc.Use();
        var title = Loc.Get("Reminder_Title");
        var message = decision.Kind == CleanupReminderKind.LowDiskSpace
            ? Loc.Format("Reminder_LowDisk", Text.Size(decision.FreeBytes ?? 0))
            : decision.DaysSinceLastScan is { } d
                ? Loc.Format("Reminder_Periodic", d)
                : Loc.Get("Reminder_PeriodicNever");

        if (_trayHost.ShowBalloon(title, message))
        {
            _lastBalloonKind = "reminder";
            _settings.LastReminderShownUtc = DateTimeOffset.UtcNow;
            SaveSettingsQuietly();
        }
    }

    private void StartBootNotificationCheck()
    {
        if (_bootNotificationChecked || _bootHistorySession is null || !_settings.BootTimeNotificationEnabled || !_settings.ShowTrayIcon)
        {
            return;
        }

        _bootNotificationChecked = true;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                if (_isExiting || !_settings.BootTimeNotificationEnabled || !_settings.ShowTrayIcon)
                {
                    return;
                }

                await _bootHistorySession.RefreshAsync().ConfigureAwait(false);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (_isExiting || _trayHost is null || !_settings.ShowTrayIcon)
                    {
                        return;
                    }

                    var snap = _bootHistorySession.Snapshot;
                    var decision = BootNotificationPolicy.Evaluate(
                        _settings.BootTimeNotificationEnabled,
                        _trayHost is not null,
                        snap,
                        _settings.LastBootNotifiedKey,
                        DateTimeOffset.UtcNow);
                    if (!decision.ShouldNotify)
                    {
                        return;
                    }

                    Loc.Use();
                    var durText = $"{decision.DurationMs / 1000.0:0.0} s";
                    var title = Loc.Get("Boot_ToastTitle");
                    string body;
                    if (decision.DeltaVsPriorAvgMs is { } delta && Math.Abs(delta) >= 500)
                    {
                        var sign = delta > 0 ? "+" : "-";
                        body = Loc.Format("Boot_ToastBodyDelta", durText, $"{sign}{Math.Abs(delta) / 1000.0:0.0} s");
                    }
                    else
                    {
                        body = Loc.Format("Boot_ToastBody", durText);
                    }

                    if (_trayHost?.ShowBalloon(title, body) == true)
                    {
                        _lastBalloonKind = "boot";
                        _settings.LastBootNotifiedKey = decision.BootInstanceKey;
                        SaveSettingsQuietly();
                    }
                });
            }
            catch (Exception)
            {
                // Best-effort background notification; never disrupt startup.
            }
        });
    }

    private void BeginMinimizeToTray()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _isHidingToTray = true;
    }

    private void SaveSettingsQuietly()
    {
        if (!_args.ContainsKey("screenshot"))
        {
            _store.Save(SettingsToSave());
        }
    }

    private void ApplyDesktopMonitorVisibility(bool show)
    {
        if (_args.ContainsKey("screenshot") || _testSpaceRoot is not null)
        {
            return;
        }

        if (show)
        {
            if (_desktopMonitor is null)
            {
                _desktopMonitor = new DesktopMonitorWindow(
                    new SystemMeter(),
                    _settings.DesktopMonitor,
                    ShowMainWindow,
                    SaveSettingsQuietly,
                    onOpenFlyout: ToggleTrayFlyout,
                    onCloseRequested: () =>
                    {
                        _settings.DesktopMonitor.Enabled = false;
                        SaveSettingsQuietly();
                        ApplyDesktopMonitorVisibility(false);
                        _main?.RefreshDesktopMonitorToggle();
                    },
                    onModeChanged: _ => _main?.RefreshDesktopMonitorSettings(),
                    onOpenBoost: () => OpenPageFromTray(Page.Boost),
                    onOpenNetwork: () => OpenPageFromTray(Page.Network));
            }

            _desktopMonitor.ApplySettings();
            _desktopMonitor.Show();
        }
        else
        {
            _desktopMonitor?.Close();
            _desktopMonitor = null;
        }
    }

    private void ApplyTrayVisibility(bool show)
    {
        if (_args.ContainsKey("screenshot") || _testSpaceRoot is not null)
        {
            return;
        }

        if (show)
        {
            if (_trayHost is null)
            {
                _trayHost = new TrayHost(
                    Loc.Get("AppName"),
                    ToggleTrayFlyout,
                    ShowMainWindow,
                    OpenPageFromTray,
                    ExitFromTray,
                    isMonitorVisible: () => _desktopMonitor is { IsVisible: true },
                    onToggleMonitor: ToggleDesktopMonitorFromTray,
                    onOpenBootTrend: OpenBootTrendFromTray,
                    onBalloonClicked: () =>
                    {
                        if (_lastBalloonKind == "boot")
                        {
                            OpenBootTrendFromTray();
                        }
                        else
                        {
                            OpenPageFromTray(Page.CleanupHub);
                        }
                    });
            }
        }
        else
        {
            _trayFlyout?.Close();
            _trayFlyout = null;
            _trayVm = null;
            _trayHost?.Dispose();
            _trayHost = null;
        }
    }

    private void ToggleDesktopMonitorFromTray()
    {
        var nextVisible = !(_desktopMonitor is { IsVisible: true });
        _settings.DesktopMonitor.Enabled = nextVisible;
        SaveSettingsQuietly();
        ApplyDesktopMonitorVisibility(nextVisible);
        _main?.RefreshDesktopMonitorToggle();
    }

    private void OpenBootTrendFromTray()
    {
        _trayFlyout?.Hide();
        ShowMainWindow();
        if (_main is not null)
        {
            _main.NavigateCommand.Execute(Page.Startup);
            _main.Startup.OpenBootTrend();
        }
    }

    private string? GetLastBootCompactText()
    {
        var snap = _bootHistorySession?.Snapshot;
        if (snap is null || snap.RecentBoots.Count == 0)
        {
            return null;
        }

        var latest = snap.RecentBoots.OrderByDescending(static b => b.BootStartUtc).First();
        return latest.DurationMs > 0
            ? Loc.Format("Tray_LastBoot", $"{latest.DurationMs / 1000.0:0.0} s")
            : null;
    }

    private void ToggleTrayFlyout()
    {
        if (_trayFlyout is { IsVisible: true })
        {
            _trayFlyout.Hide();
            return;
        }

        // Avoid immediately re-opening when clicking the tray icon triggered Deactivated -> Hide.
        if (_trayFlyout is not null && Environment.TickCount64 - _trayFlyout.LastDeactivatedTick < 250)
        {
            return;
        }

        if (_trayVm is null)
        {
            _trayVm = new TrayViewModel(
                new SystemMeter(),
                () => _main?.Snapshot ?? HealthSnapshot.Sample,
                () => (_settings.PopupMonitorEnabled, _popupEngine.TotalRecordedCount, _popupEngine.TotalBlockedCount),
                OpenPageFromTray,
                ShowMainWindow,
                ExitFromTray,
                isMonitorVisible: () => _desktopMonitor is { IsVisible: true },
                toggleMonitor: ToggleDesktopMonitorFromTray,
                getLastBootText: GetLastBootCompactText,
                openBootTrend: OpenBootTrendFromTray);
        }

        _trayFlyout ??= new TrayFlyoutWindow(_trayVm);
        _trayFlyout.PositionNearTray();
        _trayFlyout.Show();
        _trayFlyout.PositionNearTray();
        _trayFlyout.Activate();
    }

    private void ShowMainWindow()
    {
        _trayFlyout?.Hide();
        if (_window is null || !_window.IsLoaded)
        {
            ShowCurrent();
            ShutdownMode = ShutdownMode.OnLastWindowClose;
        }

        if (_window is not null)
        {
            if (!_window.IsVisible)
            {
                _window.Show();
            }

            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }

            _window.Activate();
        }
    }

    private void OpenPageFromTray(Page page)
    {
        _trayFlyout?.Hide();
        ShowMainWindow();
        _main?.NavigateCommand.Execute(page);
    }

    private void ExitFromTray()
    {
        _isExiting = true;
        _trayFlyout?.Hide();
        Shutdown();
    }

    private IReadOnlyList<SpaceRootOption> SpaceRoots()
    {
        if (_testSpaceRoot is not null)
        {
            return [new SpaceRootOption(Loc.Get("Space_RootTest"), _testSpaceRoot)];
        }

        var list = new List<SpaceRootOption>();
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile) && Directory.Exists(userProfile))
        {
            list.Add(new SpaceRootOption(Loc.Get("Space_RootUser"), userProfile));
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData) && Directory.Exists(localAppData))
        {
            list.Add(new SpaceRootOption(Loc.Get("Space_RootAppData"), localAppData));
        }

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                {
                    list.Add(new SpaceRootOption(Loc.Format("Space_RootDrive", drive.Name.TrimEnd('\\')), drive.RootDirectory.FullName));
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return list;
    }

    private static string? PickSpaceFolder()
    {
        var dialog = new OpenFolderDialog { Multiselect = false };
        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        var selected = dialog.FolderName;
        if (string.IsNullOrWhiteSpace(selected)
            || selected.StartsWith(@"\\", StringComparison.Ordinal)
            || selected.StartsWith("//", StringComparison.Ordinal)
            || !Directory.Exists(selected))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(selected);
        return Uri.TryCreate(fullPath, UriKind.Absolute, out var uri) && uri.IsUnc ? null : fullPath;
    }

    private static void RevealInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal))
        {
            return;
        }

        var fullPath = Path.GetFullPath(path);
        if ((Uri.TryCreate(fullPath, UriKind.Absolute, out var uri) && uri.IsUnc) || !Directory.Exists(fullPath))
        {
            return;
        }

        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (!File.Exists(explorer))
            {
                return;
            }

            var start = new ProcessStartInfo(explorer) { UseShellExecute = false };
            start.ArgumentList.Add(fullPath);
            using var proc = Process.Start(start);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }
    }

    private static void OpenHostsFolder() =>
        RevealInExplorer(Path.Combine(Environment.SystemDirectory, "drivers", "etc"));

    private static void RevealFileInExplorer(string filePath)
    {
        if (!UserFileSafetyPolicy.TryNormalizeLocalPath(filePath, out var fullPath) || !File.Exists(fullPath))
        {
            return;
        }

        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (!File.Exists(explorer))
            {
                return;
            }

            if (fullPath.Contains('"'))
            {
                return;
            }

            var start = new ProcessStartInfo(explorer)
            {
                UseShellExecute = false,
                Arguments = $"/select,\"{fullPath}\"",
            };
            using var proc = Process.Start(start);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }
    }

    private void ApplyEffects(bool dark)
    {
        var effects = _settings.Effects && !_args.ContainsKey("screenshot");
        Motion.Enabled = effects && SystemParameters.ClientAreaAnimation;

        // Frosted glass needs a see-through dialog, so Windows' transparency and contrast settings turn it off.
        var transparency = Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1);
        Glass.Enabled = _settings.Effects && !SystemParameters.HighContrast && transparency is not 0;
        if (_appliedGlassEnabled != Glass.Enabled || _appliedEffectsDark != dark)
        {
            Resources["GlassTintOpacity"] = Glass.Enabled ? (dark ? 0.9 : 0.92) : 1.0;
            var scrim = new SolidColorBrush(Color.FromArgb(Glass.Enabled ? (byte)0x38 : (byte)0x80, 0, 0, 0));
            scrim.Freeze();
            Resources["ScrimBrush"] = scrim;
            _appliedGlassEnabled = Glass.Enabled;
            _appliedEffectsDark = dark;
        }
    }

    private void Rebuild()
    {
        if (_main?.Overlay.IsRunning == true)
        {
            return;
        }

        _page = _main?.CurrentPage ?? _page;
        if (!_args.ContainsKey("screenshot") && !_store.Save(SettingsToSave()))
        {
            MessageBox.Show(Loc.Get("Error_SaveSettings"), Loc.Get("AppName"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // Deferred: this is usually called from a control inside the window being replaced.
        Dispatcher.BeginInvoke(ShowCurrent);
    }

    // Command-line switches apply to one run: keep the saved value unless the user changed it.
    private AppSettings SettingsToSave() => new()
    {
        Shell = _settings.Shell == _switched.Shell ? _saved.Shell ?? _settings.Shell : _settings.Shell,
        Theme = _settings.Theme == _switched.Theme ? _saved.Theme : _settings.Theme,
        ThemeStyle = _settings.ThemeStyle == _switched.ThemeStyle ? _saved.ThemeStyle : _settings.ThemeStyle,
        Language = _settings.Language == _switched.Language ? _saved.Language : _settings.Language,
        LargeText = _settings.LargeText,
        Effects = _settings.Effects,
        ShowTrayIcon = _settings.ShowTrayIcon,
        MinimizeToTray = _settings.MinimizeToTray,
        PopupMonitorEnabled = _settings.PopupMonitorEnabled,
        PopupBlockingEnabled = _settings.PopupBlockingEnabled,
        AllowOnlineRuleCheck = _settings.AllowOnlineRuleCheck,
        MultiEngineScanEnabled = _settings.MultiEngineScanEnabled,
        YaraXRulesPath = _settings.YaraXRulesPath,
        AllowOnlineUpdateCheck = _settings.AllowOnlineUpdateCheck,
        CleanupReminderEnabled = _settings.CleanupReminderEnabled,
        LowDiskReminderThresholdGb = _settings.LowDiskReminderThresholdGb,
        PeriodicReminderDays = _settings.PeriodicReminderDays,
        LastReminderShownUtc = _settings.LastReminderShownUtc,
        BootTimeNotificationEnabled = _settings.BootTimeNotificationEnabled,
        LastBootNotifiedKey = _settings.LastBootNotifiedKey,
        DesktopMonitor = _settings.DesktopMonitor.Sanitize(),
    };

    private static void SaveScreenshot(Window window, string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal))
        {
            throw new IOException("Screenshot output path cannot be empty or a UNC/device path.");
        }

        var fullPath = Path.GetFullPath(path);
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal)
            || (Uri.TryCreate(fullPath, UriKind.Absolute, out var uri) && uri.IsUnc))
        {
            throw new IOException("Screenshot output path cannot be a UNC or device path.");
        }
        var root = (FrameworkElement)window.Content;
        const double scale = 1.0;
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }

        bitmap.Render(background);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(fullPath);
        encoder.Save(stream);
    }
}
