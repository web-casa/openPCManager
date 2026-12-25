using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

public enum Page { Home, Security, Cleanup, Plans, Report, Wizard, Boost, Startup, Uninstall, Leftovers, History, Settings }

public sealed partial class NavItem(Page page, SymbolRegular icon, string emoji, string title, string status) : ObservableObject
{
    public Page Page { get; } = page;
    public SymbolRegular Icon { get; } = icon;
    public string Emoji { get; } = emoji;
    public string Title { get; } = title;
    public string Status { get; } = status;
    public string AutomationId { get; } = $"Nav_{page}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public override string ToString() => Title;
}

public sealed record IssueRow(string Text, string Deduction, string ActionText, Page Target, string Emoji)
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
        HealthSnapshot snapshot, AppSettings settings, Action rebuild, Page start, ISecurityReader security, ISystemMeter meter)
    {
        Cockpit = new(security, meter);
        Snapshot = snapshot;
        _settings = settings;
        _rebuild = rebuild;

        Modules =
        [
            new(Page.Cleanup, SymbolRegular.Broom24, Emoji.Broom, Loc.Get("Nav_Cleanup"), Loc.Format("Status_Cleanup", Gb(snapshot.CleanableGb))),
            new(Page.Boost, SymbolRegular.Rocket24, Emoji.Rocket, Loc.Get("Nav_Boost"), Loc.Format("Status_Boost", snapshot.BackgroundApps, Gb(snapshot.BackgroundMemoryGb))),
            new(Page.Startup, SymbolRegular.Power24, Emoji.HighVoltage, Loc.Get("Nav_Startup"), Loc.Format("Status_Startup", snapshot.StartupEnabled, snapshot.StartupSuggested)),
            new(Page.Uninstall, SymbolRegular.AppsList24, Emoji.Package, Loc.Get("Nav_Uninstall"), Loc.Format("Status_Uninstall", snapshot.InstalledApps)),
            new(Page.Leftovers, SymbolRegular.Shield24, Emoji.Shield, Loc.Get("Nav_Leftovers"), Loc.Format("Status_Leftovers", snapshot.Leftovers)),
        ];
        Home = new(Page.Home, SymbolRegular.Home24, Emoji.House, Loc.Get("Nav_Home"), "");
        CheckTab = new(Page.Home, SymbolRegular.Stethoscope24, Emoji.Stethoscope, Loc.Get("Nav_Check"), "");
        Security = new(Page.Security, SymbolRegular.ShieldCheckmark24, Emoji.Locked, Loc.Get("Nav_Security"), "");
        History = new(Page.History, SymbolRegular.History24, Emoji.Scroll, Loc.Get("Nav_History"), "");
        SettingsItem = new(Page.Settings, SymbolRegular.Settings24, Emoji.Gear, Loc.Get("Nav_Settings"), "");

        ClassicTabs = [CheckTab, Security, .. Modules, History, SettingsItem];
        Issues = snapshot.Issues.Select(ToRow).ToList();
        Workbench = new(Overlay);
        Plans = new(Overlay);
        Report = new(Overlay);
        Palette = new(NavigateFromPalette, PlanFor);
        Navigate(start);
    }

    public OverlayViewModel Overlay { get; } = new();
    public CockpitViewModel Cockpit { get; }
    public WorkbenchViewModel Workbench { get; }
    public PlansViewModel Plans { get; }
    public ReportViewModel Report { get; }
    public WizardViewModel Wizard { get; } = new();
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
    public NavItem History { get; }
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
    public string ScoreTitle => Loc.Format("Classic_Title", Snapshot.Issues.Count);

    [ObservableProperty]
    public partial Page CurrentPage { get; private set; }

    public bool IsHome => CurrentPage == Page.Home;
    public bool IsSettings => CurrentPage == Page.Settings;
    public bool IsSecurity => CurrentPage == Page.Security;
    // The security page shows this PC; every other page is still sample data.
    public string WindowTitle => Loc.Get(IsSecurity ? "AppTitle" : "AppTitleSample");
    public string FooterNote => Loc.Get(IsSecurity ? "Classic_RealNote" : "Classic_SampleNote");
    public bool IsPlans => CurrentPage == Page.Plans;
    public bool IsWizard => CurrentPage == Page.Wizard;
    // The classic interface shows cleanup as the large-text checklist, not the workbench.
    public bool IsWorkbench => CurrentPage == Page.Cleanup && !IsClassic;
    public bool IsReport => CurrentPage == Page.Report || (CurrentPage == Page.Cleanup && IsClassic);
    public bool IsPlaceholder => CurrentPage is Page.Boost or Page.Startup or Page.Uninstall or Page.Leftovers or Page.History;
    public bool IsScrolling => !IsWorkbench && !IsReport;
    public string PageTitle => Loc.Get("Title_" + CurrentPage);
    public string PageEmoji => AllItems.FirstOrDefault(i => i.Page == CurrentPage)?.Emoji ?? Emoji.Sparkles;

    private IEnumerable<NavItem> AllItems => [Home, Security, .. Modules, History, SettingsItem];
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
    [RelayCommand]
    private void SwitchShell() =>
        SelectedShell = SelectedShell == ShellMode.Simple ? ShellMode.Classic : ShellMode.Simple;

    private IssueRow ToRow(HealthIssue issue)
    {
        var deduction = Loc.Format("Classic_Deduction", issue.Deduction);
        return issue.Kind switch
        {
            IssueKind.LowDiskSpace => new(Loc.Format("Issue_Disk", Gb(Snapshot.CleanableGb)), deduction, Loc.Get("Action_Clean"), Page.Cleanup, Emoji.Broom),
            IssueKind.SlowStartup => new(Loc.Format("Issue_Startup", Snapshot.StartupSuggested), deduction, Loc.Get("Action_View"), Page.Startup, Emoji.HighVoltage),
            IssueKind.Leftovers => new(Loc.Format("Issue_Leftovers", Snapshot.Leftovers), deduction, Loc.Get("Action_Handle"), Page.Leftovers, Emoji.Shield),
            _ => throw new ArgumentOutOfRangeException(nameof(issue)),
        };
    }

    private static string Gb(double value) => Text.Gb(value);

    private static GridLength Star(double value) => new(value, GridUnitType.Star);
}
