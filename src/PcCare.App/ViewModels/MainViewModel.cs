using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcCare.Core;

namespace PcCare.App.ViewModels;

public enum Page { Home, Cleanup, Boost, Startup, Uninstall, Leftovers, History, Settings }

public sealed partial class NavItem(Page page, string icon, string title, string status) : ObservableObject
{
    public Page Page { get; } = page;
    public string Icon { get; } = icon;
    public string Title { get; } = title;
    public string Status { get; } = status;
    public string AutomationId { get; } = $"Nav_{page}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed record IssueRow(string Text, string Deduction, string ActionText, Page Target);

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

    public MainViewModel(HealthSnapshot snapshot, AppSettings settings, Action rebuild, Page start)
    {
        Snapshot = snapshot;
        _settings = settings;
        _rebuild = rebuild;

        Modules =
        [
            new(Page.Cleanup, "\uEA99", Loc.Get("Nav_Cleanup"), Loc.Format("Status_Cleanup", Gb(snapshot.CleanableGb))),
            new(Page.Boost, "\uEC4A", Loc.Get("Nav_Boost"), Loc.Format("Status_Boost", snapshot.BackgroundApps, Gb(snapshot.BackgroundMemoryGb))),
            new(Page.Startup, "\uE7E8", Loc.Get("Nav_Startup"), Loc.Format("Status_Startup", snapshot.StartupEnabled, snapshot.StartupSuggested)),
            new(Page.Uninstall, "\uE71D", Loc.Get("Nav_Uninstall"), Loc.Format("Status_Uninstall", snapshot.InstalledApps)),
            new(Page.Leftovers, "\uEA18", Loc.Get("Nav_Leftovers"), Loc.Format("Status_Leftovers", snapshot.Leftovers)),
        ];
        Home = new(Page.Home, "\uE80F", Loc.Get("Nav_Home"), "");
        CheckTab = new(Page.Home, "\uE9D9", Loc.Get("Nav_Check"), "");
        History = new(Page.History, "\uE81C", Loc.Get("Nav_History"), "");
        SettingsItem = new(Page.Settings, "\uE713", Loc.Get("Nav_Settings"), "");

        Issues = snapshot.Issues.Select(ToRow).ToList();
        Navigate(start);
    }

    public HealthSnapshot Snapshot { get; }
    public NavItem Home { get; }
    public NavItem CheckTab { get; }
    public NavItem History { get; }
    public NavItem SettingsItem { get; }
    public IReadOnlyList<NavItem> Modules { get; }
    public IReadOnlyList<IssueRow> Issues { get; }
    public IReadOnlyList<NavItem> ClassicTabs => [CheckTab, .. Modules, History, SettingsItem];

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
    public bool IsPlaceholder => !IsHome && !IsSettings;
    public string PageTitle => AllItems.First(i => i.Page == CurrentPage).Title;

    private IEnumerable<NavItem> AllItems => [Home, .. Modules, History, SettingsItem];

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
        CurrentPage = page;
        foreach (var item in AllItems.Append(CheckTab))
        {
            item.IsSelected = item.Page == page;
        }

        OnPropertyChanged(nameof(IsHome));
        OnPropertyChanged(nameof(IsSettings));
        OnPropertyChanged(nameof(IsPlaceholder));
        OnPropertyChanged(nameof(PageTitle));
    }

    [RelayCommand]
    private void SwitchShell() =>
        SelectedShell = SelectedShell == ShellMode.Simple ? ShellMode.Classic : ShellMode.Simple;

    private IssueRow ToRow(HealthIssue issue)
    {
        var deduction = Loc.Format("Classic_Deduction", issue.Deduction);
        return issue.Kind switch
        {
            IssueKind.LowDiskSpace => new(Loc.Format("Issue_Disk", Gb(Snapshot.CleanableGb)), deduction, Loc.Get("Action_Clean"), Page.Cleanup),
            IssueKind.SlowStartup => new(Loc.Format("Issue_Startup", Snapshot.StartupSuggested), deduction, Loc.Get("Action_View"), Page.Startup),
            IssueKind.Leftovers => new(Loc.Format("Issue_Leftovers", Snapshot.Leftovers), deduction, Loc.Get("Action_Handle"), Page.Leftovers),
            _ => throw new ArgumentOutOfRangeException(nameof(issue)),
        };
    }

    private static string Gb(double value) => Loc.Format("Unit_Gb", value);

    private static GridLength Star(double value) => new(value, GridUnitType.Star);
}
