using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Uninstall;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

public enum Page { Home, Security, Cleanup, Plans, Report, Wizard, Boost, Startup, Uninstall, Leftovers, History, Settings }

public sealed partial class NavItem(Page page, SymbolRegular icon, string picture, string title, string status) : ObservableObject
{
    public Page Page { get; } = page;
    public SymbolRegular Icon { get; } = icon;
    public string Picture { get; } = picture;
    public string Title { get; } = title;
    public string Status { get; } = status;
    public string AutomationId { get; } = $"Nav_{page}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public override string ToString() => Title;
}

public sealed record IssueRow(string Text, string Deduction, string ActionText, Page Target, string Picture)
{
    public override string ToString() => Text;
}

public sealed record Choice<T>(T Value, string Label)
{
    // UI Automation and screen readers use this as the list item's name.
    public override string ToString() => Label;
}

/// <summary>Shared by both interfaces; neither has its own data or rules.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly Action _rebuild;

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
        Func<IReadOnlyList<LeftoverBackupRecord>>? loadAdminLeftoverBackups = null)
    {
        var env = runtimeEnv ?? new AppRuntimeEnvironment(false, false, null);
        IsElevated = env.IsElevated;
        IsInstalledBuild = env.IsInstalledBuild;
        Scan = new(session);
        Snapshot = snapshot;
        _settings = settings;
        _rebuild = rebuild;
        Overlay = new(executeClean, OnRealCleanFinished, maxExecutableRisk, isTestRoot);
        Cockpit = new(security, meter, Overlay, readPuaBackup, executePua, env.IsInstalledBuild);
        Overlay.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OverlayViewModel.IsRunning))
            {
                SwitchShellCommand.NotifyCanExecuteChanged();
            }
        };

        Modules =
        [
            new(Page.Cleanup, SymbolRegular.Broom24, Art.Clean, Loc.Get("Nav_Cleanup"), Loc.Format("Status_Cleanup", Gb(snapshot.CleanableGb))),
            new(Page.Boost, SymbolRegular.Rocket24, Art.Boost, Loc.Get("Nav_Boost"), Loc.Format("Status_Boost", snapshot.BackgroundApps, Gb(snapshot.BackgroundMemoryGb))),
            new(Page.Startup, SymbolRegular.Power24, Art.Startup, Loc.Get("Nav_Startup"), Loc.Format("Status_Startup", snapshot.StartupEnabled, snapshot.StartupSuggested)),
            new(Page.Uninstall, SymbolRegular.AppsList24, Art.Uninstall, Loc.Get("Nav_Uninstall"), Loc.Format("Status_Uninstall", snapshot.InstalledApps)),
            new(Page.Leftovers, SymbolRegular.Shield24, Art.Leftovers, Loc.Get("Nav_Leftovers"), Loc.Format("Status_Leftovers", snapshot.Leftovers)),
        ];
        Home = new(Page.Home, SymbolRegular.Home24, Art.Check, Loc.Get("Nav_Home"), "");
        CheckTab = new(Page.Home, SymbolRegular.Stethoscope24, Art.Check, Loc.Get("Nav_Check"), "");
        Security = new(Page.Security, SymbolRegular.ShieldCheckmark24, Art.Security, Loc.Get("Nav_Security"), "");
        HistoryItem = new(Page.History, SymbolRegular.History24, Art.History, Loc.Get("Nav_History"), "");
        SettingsItem = new(Page.Settings, SymbolRegular.Settings24, Art.Settings, Loc.Get("Nav_Settings"), "");

        ClassicTabs = [CheckTab, Security, .. Modules, HistoryItem, SettingsItem];
        Issues = snapshot.Issues.Select(ToRow).ToList();
        Boost = new(Overlay, processReader, executeProcessClose, Environment.ProcessId, processAncestors);
        Startup = new(Overlay, startupReader, executeStartup, executeMachineStartup, readStartupBackup);
        Uninstall = new(Overlay, env.IsElevated, installedAppReader, executeUninstall, () => Navigate(Page.Leftovers));
        Leftovers = new(Overlay, leftoverReader, executeLeftoverRemove, executeLeftoverRestore, loadLeftoverBackups, executeMachineLeftover, loadAdminLeftoverBackups);
        History = new(Overlay, journal, quarantine);
        Workbench = new(Overlay, session);
        Plans = new(Overlay, openPlan);
        Report = new(Overlay, session);
        Wizard = isTestRoot ? new() : new(session, executeClean, maxExecutableRisk, startupReader, executeStartup);
        Palette = new(NavigateFromPalette, PlanFor, () => session.Snapshot);
        if (session.Snapshot is { } earlier)
        {
            Plans.Load(earlier);
        }

        _loaded = session.Snapshot;
        session.Changed += OnScanChanged;
        Navigate(start);
    }

    private ScanSnapshot? _loaded;

    public ScanViewModel Scan { get; }

    /// <summary>Stops listening to the scan, which outlives this window.</summary>
    public void Detach() => Scan.Session.Changed -= OnScanChanged;

    private void OnScanChanged()
    {
        // The language may have changed since the scan was started.
        Loc.Use();
        Scan.Refresh();
        // Progress reports leave the lists alone; only a new result rebuilds them.
        if (Scan.Session.Snapshot is { } snapshot && !ReferenceEquals(snapshot, _loaded))
        {
            _loaded = snapshot;
            Workbench.Load();
            Plans.Load(snapshot);
            Report.Load();
        }

        OnPropertyChanged(nameof(ShowReportState));
        OnPropertyChanged(nameof(ShowReportList));
    }

    private void OnRealCleanFinished() => History.Load();

    public OverlayViewModel Overlay { get; }
    public bool IsElevated { get; }
    public bool IsInstalledBuild { get; }
    public CockpitViewModel Cockpit { get; }
    public BoostViewModel Boost { get; }
    public StartupViewModel Startup { get; }
    public UninstallViewModel Uninstall { get; }
    public LeftoversViewModel Leftovers { get; }
    public HistoryViewModel History { get; }
    public WorkbenchViewModel Workbench { get; }
    public PlansViewModel Plans { get; }
    public ReportViewModel Report { get; }
    public WizardViewModel Wizard { get; }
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

    public HealthSnapshot Snapshot { get; }
    public NavItem Home { get; }
    public NavItem CheckTab { get; }
    public NavItem Security { get; }
    public NavItem HistoryItem { get; }
    public NavItem SettingsItem { get; }
    public IReadOnlyList<NavItem> Modules { get; }
    public IReadOnlyList<IssueRow> Issues { get; }
    // Built once: a new list on every navigation would recreate the tabs and drop keyboard focus.
    public IReadOnlyList<NavItem> ClassicTabs { get; }

    public string DiskFree => Gb(Snapshot.DiskFreeGb);
    public string DiskTotal => Loc.Format("Home_DiskTotal", Gb(Snapshot.DiskTotalGb));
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
    public string ScoreTitle => Loc.Format("Classic_Title", Snapshot.Issues.Count);

    [ObservableProperty]
    public partial Page CurrentPage { get; private set; }

    public bool IsHome => CurrentPage == Page.Home;
    public bool IsSettings => CurrentPage == Page.Settings;
    public bool IsSecurity => CurrentPage == Page.Security;
    // Security, cleanup, plans (and history when real records are attached) show this PC; other pages are sample data.
    public bool ShowsThisPc =>
        CurrentPage is Page.Security or Page.Cleanup or Page.Plans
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

    private IEnumerable<NavItem> AllItems => [Home, Security, .. Modules, HistoryItem, SettingsItem];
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

        CurrentPage = page;

        // Sub-pages keep their parent highlighted.
        var highlight = page switch
        {
            Page.Plans => Page.Cleanup,
            Page.Report or Page.Wizard => Page.Home,
            _ => page,
        };
        foreach (var item in AllItems.Append(CheckTab))
        {
            item.IsSelected = item.Page == highlight;
        }

        OnPropertyChanged(string.Empty);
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
        var deduction = Loc.Format("Classic_Deduction", issue.Deduction);
        return issue.Kind switch
        {
            IssueKind.LowDiskSpace => new(Loc.Format("Issue_Disk", Gb(Snapshot.CleanableGb)), deduction, Loc.Get("Action_Clean"), Page.Cleanup, Art.Clean),
            IssueKind.SlowStartup => new(Loc.Format("Issue_Startup", Snapshot.StartupSuggested), deduction, Loc.Get("Action_View"), Page.Startup, Art.Startup),
            IssueKind.Leftovers => new(Loc.Format("Issue_Leftovers", Snapshot.Leftovers), deduction, Loc.Get("Action_Handle"), Page.Leftovers, Art.Leftovers),
            _ => throw new ArgumentOutOfRangeException(nameof(issue)),
        };
    }

    private static string Gb(double value) => Text.Gb(value);

    private static GridLength Star(double value) => new(value, GridUnitType.Star);
}
