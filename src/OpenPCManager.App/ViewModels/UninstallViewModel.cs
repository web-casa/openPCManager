using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Uninstall;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;


public enum UninstallTab { Installed, Updates, Runtimes }

public enum UninstallKindFilter { All, Desktop, Store }

public enum UninstallSortOrder { SizeDesc, NameAsc, InstallDateDesc }

public sealed record OrphanFolderRow(
    string Path,
    string DetailText,
    string ReasonText,
    string AutomationId,
    string ActionName)
{
    public override string ToString() => $"{Path} {DetailText}";
}

public sealed record RelatedEntryRow(
    RelatedEntryKind Kind,
    string Name,
    string Location,
    string TargetPath,
    string KindLabel,
    string ActionLabel,
    string AutomationId)
{
    public override string ToString() => $"{Name} {Location}";
}

public sealed record DiffLeftoverRow(
    string Id,
    string Name,
    string Location,
    string MissingTarget,
    string KindLabel)
{
    public override string ToString() => $"{Name} {Location}";
}

// A class, not a record: WPF keeps an accessibility node per equal item, and after a search it
// would hand a screen reader the node of the row that was removed.
public sealed partial class AppRow : ObservableObject
{
    public AppRow(InstalledApp app, double share)
    {
        App = app;
        Share = share;
        Name = Text.App(app.Id);
        Initial = Name.TrimStart('[')[..1];
        SizeText = Text.Gb(app.SizeGb);
        Source = Loc.Get(app.FromStore ? "Uninstall_Store" : "Uninstall_Desktop");
        LastUsed = app.DaysUnused >= 30 ? Loc.Format("Uninstall_Unused", app.DaysUnused) : Loc.Get("Uninstall_Recent");
        SubtitleText = $"{Source} · {LastUsed}";
        IsStore = app.FromStore;
        ScopeText = Source;
        AutomationId = "Uninstall_" + app.Id;
        DetailsAutomationId = "Uninstall_Details_" + app.Id;
        OpenFolderAutomationId = "Uninstall_Open_" + app.Id;
        ActionName = $"{Loc.Get("Uninstall_Action")} {Name}";
    }

    public AppRow(InstalledSoftware software, double share, ImageSource? iconImage = null)
    {
        Software = software;
        Share = share;
        IconImage = iconImage;
        Name = software.Name;
        Initial = string.IsNullOrEmpty(software.Name) ? "?" : software.Name.TrimStart('[')[..1].ToUpperInvariant();
        SizeText = software.EstimatedBytes > 0 ? Text.Size(software.EstimatedBytes) : "—";
        IsStore = software.Kind == AppInstallKind.Store;
        Source = Loc.Get(IsStore ? "Uninstall_Store" : "Uninstall_Desktop");
        Publisher = software.Publisher;
        Version = software.Version;
        HasVersion = !string.IsNullOrWhiteSpace(software.Version);
        InstallDateText = software.InstalledOn is { } d ? d.LocalDateTime.ToString("d") : "";
        LastUsed = InstallDateText.Length > 0 ? InstallDateText
            : !string.IsNullOrWhiteSpace(software.Publisher) ? software.Publisher
            : software.Version;
        var parts = new List<string> { Source };
        if (!string.IsNullOrWhiteSpace(Publisher))
        {
            parts.Add(Publisher);
        }

        if (HasVersion)
        {
            parts.Add($"v{Version}");
        }

        if (InstallDateText.Length > 0)
        {
            parts.Add(InstallDateText);
        }

        SubtitleText = string.Join(" · ", parts);
        ScopeText = Loc.Get("UninstallScope_" + software.Scope);
        InstallLocation = software.InstallLocation ?? "";
        HasInstallLocation = !string.IsNullOrWhiteSpace(InstallLocation)
            && !IsStore
            && UninstallDiffPolicy.TryNormalizeLocalDirectory(InstallLocation, out _);
        CommandPreview = IsStore ? (software.PackageFullName ?? "") : (software.UninstallCommand ?? "");
        HasCommandPreview = CommandPreview.Length > 0;
        DetailCommandLabel = Loc.Get(IsStore ? "Uninstall_DetailPackage" : "Uninstall_DetailCommand");
        IsProtected = software.IsProtected;
        AutomationId = "Uninstall_" + software.Id;
        DetailsAutomationId = "Uninstall_Details_" + software.Id;
        OpenFolderAutomationId = "Uninstall_Open_" + software.Id;
        ActionName = $"{Loc.Get("Uninstall_Action")} {Name}";
    }

    public InstalledApp? App { get; }
    public InstalledSoftware? Software { get; }
    public double Share { get; }
    public ImageSource? IconImage { get; }
    public bool HasIconImage => IconImage is not null;
    public bool ShowInitialFallback => IconImage is null;
    public string Name { get; }
    public string Initial { get; }
    public string SizeText { get; }
    public string Source { get; }
    public string LastUsed { get; }
    public string SubtitleText { get; }
    public string Publisher { get; } = "";
    public string Version { get; } = "";
    public bool HasVersion { get; }
    public bool HasPublisher => Publisher.Length > 0;
    public string InstallDateText { get; } = "";
    public bool HasInstallDate => InstallDateText.Length > 0;
    public string ScopeText { get; } = "";
    public string InstallLocation { get; } = "";
    public bool HasInstallLocation { get; }
    public string CommandPreview { get; } = "";
    public bool HasCommandPreview { get; }
    public bool IsStore { get; }
    public string DetailCommandLabel { get; } = "";
    public bool IsProtected { get; }
    public bool CanUninstallRow => !IsProtected;
    public bool HasDetails => Software is not null;
    public string AutomationId { get; }
    public string DetailsAutomationId { get; }
    public string OpenFolderAutomationId { get; }
    public string ActionName { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsToggleText))]
    public partial bool IsExpanded { get; set; }

    public string DetailsToggleText => Loc.Get(IsExpanded ? "Uninstall_HideDetails" : "Uninstall_Details");
    public override string ToString() => Name;
}

public sealed partial class UninstallViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly IInstalledAppReader? _reader;
    private readonly Func<ApprovedUninstall, CancellationToken, UninstallResult>? _executeUninstall;
    private readonly Action? _onOpenLeftovers;
    private readonly UninstallDiffEngine? _diffEngine;
    private readonly Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? _executeLeftoverRemove;
    private readonly Action<string>? _revealFolder;
    private readonly Action? _onOpenContextMenu;
    private readonly Action? _onOpenStartup;
    private readonly Action? _onLeftoversChanged;
    private readonly Func<string?, ImageSource?> _loadIcon;
    private readonly IZombieUninstallerDetector? _zombieDetector;
    private readonly IWinGetService? _winGetService;
    private int _winGetSeq;
    private UninstallPreSnapshot? _activePreSnapshot;

    public RuntimeCatalogViewModel Runtimes { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalledTab))]
    [NotifyPropertyChangedFor(nameof(IsUpdatesTab))]
    [NotifyPropertyChangedFor(nameof(IsRuntimesTab))]
    public partial UninstallTab ActiveTab { get; set; } = UninstallTab.Installed;

    public bool IsInstalledTab => ActiveTab == UninstallTab.Installed;
    public bool IsUpdatesTab => ActiveTab == UninstallTab.Updates;
    public bool IsRuntimesTab => ActiveTab == UninstallTab.Runtimes;

    [RelayCommand]
    private void SelectTab(UninstallTab tab) => ActiveTab = tab;

    public void OpenOfficialRuntimes(string? runtimeId = null)
    {
        ActiveTab = UninstallTab.Runtimes;
        Runtimes.HighlightRuntimeId(runtimeId);
    }

    public UninstallViewModel(
        OverlayViewModel overlay,
        bool isElevated = false,
        IInstalledAppReader? reader = null,
        Func<ApprovedUninstall, CancellationToken, UninstallResult>? executeUninstall = null,
        Action? onOpenLeftovers = null,
        UninstallDiffEngine? diffEngine = null,
        Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? executeLeftoverRemove = null,
        Action<string>? revealFolder = null,
        Action? onOpenContextMenu = null,
        Action? onOpenStartup = null,
        Action? onLeftoversChanged = null,
        Func<string?, ImageSource?>? loadIcon = null,
        IZombieUninstallerDetector? zombieDetector = null,
        IWinGetService? winGetService = null,
        Action<RuntimeWinGetCommand, Action>? requestWinGetAction = null,
        Action<string>? copyText = null,
        Action<string>? openOfficialUrl = null,
        WinGetIgnoreStore? winGetIgnoreStore = null,
        Func<string, string, bool>? isAppRunning = null)
    {
        _overlay = overlay;
        IsElevated = isElevated;
        _reader = reader;
        _executeUninstall = executeUninstall;
        _onOpenLeftovers = onOpenLeftovers;
        _diffEngine = diffEngine;
        _executeLeftoverRemove = executeLeftoverRemove;
        _revealFolder = revealFolder;
        _onOpenContextMenu = onOpenContextMenu;
        _onOpenStartup = onOpenStartup;
        _onLeftoversChanged = onLeftoversChanged;
        _loadIcon = loadIcon ?? AppIconLoader.Load;
        _zombieDetector = zombieDetector;
        _winGetService = winGetService;
        Runtimes = new RuntimeCatalogViewModel(requestWinGetAction, winGetService, copyText, openOfficialUrl, winGetIgnoreStore, isAppRunning);
        KindFilters =
        [
            new(UninstallKindFilter.All, Loc.Get("Uninstall_FilterAll")),
            new(UninstallKindFilter.Desktop, Loc.Get("Uninstall_Desktop")),
            new(UninstallKindFilter.Store, Loc.Get("Uninstall_Store")),
        ];
        SortOrders =
        [
            new(UninstallSortOrder.SizeDesc, Loc.Get("Uninstall_SortSize")),
            new(UninstallSortOrder.NameAsc, Loc.Get("Uninstall_SortName")),
            new(UninstallSortOrder.InstallDateDesc, Loc.Get("Uninstall_SortDate")),
        ];
        Rows = [];
        Shown = [];
        Load();
    }

    public bool IsReal => _reader is not null && _executeUninstall is not null;
    public bool CanCheckWinGet => _winGetService is not null && !IsCheckingWinGet;
    public bool HasWinGetService => _winGetService is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasZombieEntries))]
    public partial int ZombieCount { get; private set; }

    public bool HasZombieEntries => ZombieCount > 0;
    public string ZombieBadgeText => Loc.Format("Uninstall_ZombieCount", ZombieCount);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckWinGet))]
    public partial bool IsCheckingWinGet { get; private set; }

    [ObservableProperty]
    public partial string WinGetStatusText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasWinGetStatus { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWinGetUpdates))]
    public partial IReadOnlyList<WinGetUpgradeItem> WinGetUpdates { get; private set; } = [];

    public bool HasWinGetUpdates => WinGetUpdates.Count > 0;

    [RelayCommand]
    private async Task CheckWinGetUpdatesAsync(CancellationToken cancel = default)
    {
        if (_winGetService is null || IsCheckingWinGet)
        {
            return;
        }

        var seq = Interlocked.Increment(ref _winGetSeq);
        IsCheckingWinGet = true;
        WinGetStatusText = Loc.Get("Uninstall_WinGetChecking");
        HasWinGetStatus = true;
        try
        {
            var res = await _winGetService.CheckUpgradesAsync(cancel);
            if (seq != Volatile.Read(ref _winGetSeq))
            {
                return;
            }

            if (!res.Succeeded)
            {
                WinGetUpdates = [];
                WinGetStatusText = Loc.Format("Uninstall_WinGetError", res.Detail ?? res.Error);
                return;
            }

            WinGetUpdates = res.Items;
            WinGetStatusText = res.Items.Count == 0
                ? Loc.Get("Uninstall_WinGetEmpty")
                : Loc.Format("Uninstall_WinGetCount", res.Items.Count);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (seq == Volatile.Read(ref _winGetSeq))
            {
                IsCheckingWinGet = false;
            }
        }
    }
    public bool HasLeftoverShortcut => _onOpenLeftovers is not null;
    public bool CanRevealFolder => _revealFolder is not null;
    public bool IsElevated { get; }
    public IReadOnlyList<Choice<UninstallKindFilter>> KindFilters { get; }
    public IReadOnlyList<Choice<UninstallSortOrder>> SortOrders { get; }
    public IReadOnlyList<AppRow> Rows { get; private set; }
    public string CountText => string.IsNullOrWhiteSpace(Search) && SelectedKindFilter == UninstallKindFilter.All
        ? (IsReal ? Loc.Format("Uninstall_RealCount", Rows.Count) : Loc.Format("Uninstall_Count", Rows.Count, HealthSnapshot.Sample.InstalledApps))
        : Loc.Format("Uninstall_Matches", Shown.Count, Rows.Count);
    public bool IsEmpty => Shown.Count == 0;
    public bool HasMatches => !IsEmpty;

    /// <summary>The rows matching the search and filter, as new objects each time.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<AppRow> Shown { get; private set; }

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial UninstallKindFilter SelectedKindFilter { get; set; } = UninstallKindFilter.All;

    [ObservableProperty]
    public partial UninstallSortOrder SelectedSortOrder { get; set; } = UninstallSortOrder.SizeDesc;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiffWaiting))]
    [NotifyPropertyChangedFor(nameof(IsDiffStillInstalled))]
    [NotifyPropertyChangedFor(nameof(IsDiffClean))]
    [NotifyPropertyChangedFor(nameof(HasDiffFindings))]
    [NotifyPropertyChangedFor(nameof(DiffStatusText))]
    [NotifyPropertyChangedFor(nameof(DiffStatusTone))]
    [NotifyPropertyChangedFor(nameof(DiffSummaryNote))]
    [NotifyPropertyChangedFor(nameof(ScanDiffButtonText))]
    [NotifyCanExecuteChangedFor(nameof(ScanDiffCommand))]
    public partial bool HasDiffSession { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiffTitleText))]
    public partial string DiffAppName { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiffStatusText))]
    [NotifyPropertyChangedFor(nameof(DiffSummaryNote))]
    [NotifyCanExecuteChangedFor(nameof(ScanDiffCommand))]
    [NotifyCanExecuteChangedFor(nameof(CleanDiffUserLeftoversCommand))]
    public partial bool IsDiffScanning { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UninstallCommand))]
    public partial bool IsPreparingUninstall { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiffReport))]
    [NotifyPropertyChangedFor(nameof(IsDiffWaiting))]
    [NotifyPropertyChangedFor(nameof(IsDiffStillInstalled))]
    [NotifyPropertyChangedFor(nameof(IsDiffClean))]
    [NotifyPropertyChangedFor(nameof(HasDiffFindings))]
    [NotifyPropertyChangedFor(nameof(DiffStatusText))]
    [NotifyPropertyChangedFor(nameof(DiffStatusTone))]
    [NotifyPropertyChangedFor(nameof(DiffSummaryNote))]
    [NotifyPropertyChangedFor(nameof(DiffUserLeftovers))]
    [NotifyPropertyChangedFor(nameof(HasDiffUserLeftovers))]
    [NotifyPropertyChangedFor(nameof(DiffUserCleanButtonText))]
    [NotifyPropertyChangedFor(nameof(DiffMachineLeftovers))]
    [NotifyPropertyChangedFor(nameof(HasDiffMachineLeftovers))]
    [NotifyPropertyChangedFor(nameof(DiffOrphanFolders))]
    [NotifyPropertyChangedFor(nameof(HasDiffOrphanFolders))]
    [NotifyPropertyChangedFor(nameof(DiffRelatedEntries))]
    [NotifyPropertyChangedFor(nameof(HasDiffRelatedEntries))]
    [NotifyPropertyChangedFor(nameof(ScanDiffButtonText))]
    [NotifyCanExecuteChangedFor(nameof(CleanDiffUserLeftoversCommand))]
    public partial UninstallDiffReport? DiffReport { get; private set; }

    public string DiffTitleText => Loc.Format("Uninstall_DiffTitle", DiffAppName);
    public bool HasDiffReport => DiffReport is not null;
    public bool IsDiffWaiting => HasDiffSession && !IsDiffScanning && DiffReport is null;
    public bool IsDiffStillInstalled => DiffReport is { AppRemovedFromInventory: false };
    public bool IsDiffClean => DiffReport is { AppRemovedFromInventory: true, HasAnyFindings: false };
    public bool HasDiffFindings => DiffReport is { HasAnyFindings: true };
    public string ScanDiffButtonText => Loc.Get(DiffReport is null ? "Uninstall_DiffScan" : "Uninstall_DiffRescan");

    public string DiffStatusText =>
        IsDiffScanning ? Loc.Get("Uninstall_DiffScanning")
        : DiffReport is null ? Loc.Get("Uninstall_DiffStatusWaiting")
        : !DiffReport.AppRemovedFromInventory ? Loc.Get("Uninstall_DiffStatusStillInstalled")
        : !DiffReport.HasAnyFindings ? Loc.Get("Uninstall_DiffStatusClean")
        : Loc.Format("Uninstall_DiffStatusFound", DiffReport.TotalFindingCount);

    public Tone DiffStatusTone =>
        IsDiffScanning || DiffReport is null ? Tone.Brand
        : !DiffReport.AppRemovedFromInventory ? Tone.Warn
        : !DiffReport.HasAnyFindings ? Tone.Good
        : Tone.Warn;

    public string DiffSummaryNote =>
        IsDiffScanning ? Loc.Get("Uninstall_DiffScanningNote")
        : DiffReport is null ? Loc.Get("Uninstall_DiffWaitingNote")
        : !DiffReport.AppRemovedFromInventory ? Loc.Get("Uninstall_DiffStillInstalledNote")
        : !DiffReport.HasAnyFindings ? Loc.Get("Uninstall_DiffCleanNote")
        : Loc.Get("Uninstall_DiffFindingsNote");

    public IReadOnlyList<DiffLeftoverRow> DiffUserLeftovers =>
        DiffReport?.RemovableUserLeftovers
            .Select(i => new DiffLeftoverRow(i.Id, i.Name, i.Location, i.MissingTarget, Loc.Get("LeftoverKind_" + i.Kind)))
            .ToList() ?? [];

    public bool HasDiffUserLeftovers => DiffUserLeftovers.Count > 0;
    public bool CanCleanDiffUserLeftoversNow => !IsDiffScanning && _executeLeftoverRemove is not null && (DiffReport?.RemovableUserLeftovers.Count ?? 0) > 0;
    public string DiffUserCleanButtonText => Loc.Format("Uninstall_DiffCleanUser", DiffReport?.RemovableUserLeftovers.Count ?? 0);

    public IReadOnlyList<DiffLeftoverRow> DiffMachineLeftovers =>
        DiffReport?.ElevatedOrReadOnlyLeftovers
            .Select(i => new DiffLeftoverRow(i.Id, i.Name, i.Location, i.MissingTarget, Loc.Get("LeftoverKind_" + i.Kind)))
            .ToList() ?? [];

    public bool HasDiffMachineLeftovers => DiffMachineLeftovers.Count > 0;

    public IReadOnlyList<OrphanFolderRow> DiffOrphanFolders =>
        DiffReport?.OrphanFolders
            .Select(f =>
            {
                var detail = f.Truncated
                    ? Loc.Format("Uninstall_DiffFolderDetailTruncated", Text.Size(f.Bytes), f.FileCount)
                    : Loc.Format("Uninstall_DiffFolderDetail", Text.Size(f.Bytes), f.FileCount);
                var reason = Loc.Get(f.Reason == OrphanFolderReason.InstallLocationStillPresent
                    ? "Uninstall_DiffFolderInstalled"
                    : "Uninstall_DiffFolderInferred");
                return new OrphanFolderRow(
                    f.Path,
                    detail,
                    reason,
                    "Uninstall_OrphanOpen_" + unchecked((uint)f.Path.GetHashCode(StringComparison.OrdinalIgnoreCase)),
                    Loc.Get("Space_OpenFolder"));
            })
            .ToList() ?? [];

    public bool HasDiffOrphanFolders => DiffOrphanFolders.Count > 0;

    public IReadOnlyList<RelatedEntryRow> DiffRelatedEntries =>
        DiffReport?.RelatedEntries
            .Select(r => new RelatedEntryRow(
                r.Kind,
                r.Name,
                r.Location,
                r.TargetPath,
                Loc.Get(r.Kind == RelatedEntryKind.ContextMenu ? "Nav_ContextMenu" : "Nav_Startup"),
                Loc.Get(r.Kind == RelatedEntryKind.ContextMenu ? "Uninstall_DiffOpenContextMenu" : "Uninstall_DiffOpenStartup"),
                "Uninstall_Related_" + r.Id))
            .ToList() ?? [];

    public bool HasDiffRelatedEntries => DiffRelatedEntries.Count > 0;

    public void Load()
    {
        if (!IsReal)
        {
            var largest = SampleLists.Apps.Max(a => a.SizeGb);
            Rows = SampleLists.Apps.Select(a => new AppRow(a, a.SizeGb / largest)).ToList();
        }
        else
        {
            IReadOnlyList<InstalledSoftware> apps = [];
            try
            {
                apps = _reader!.ListAll();
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
            {
            }

            var largest = apps.Select(a => (double)a.EstimatedBytes).DefaultIfEmpty(0).Max();
            Rows = apps.Select(a => new AppRow(a, largest > 0 ? a.EstimatedBytes / largest : 0, _loadIcon(a.IconLocation))).ToList();
            if (_zombieDetector is { } zd)
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        var found = zd.Detect(apps, checkSignatures: false);
                        ZombieCount = found.Count;
                        OnPropertyChanged(nameof(ZombieBadgeText));
                    }
                    catch (Exception)
                    {
                    }
                });
            }
        }

        ApplyFilter();
    }

    [RelayCommand]
    private void Refresh() => Load();

    [RelayCommand]
    private void OpenLeftovers() => _onOpenLeftovers?.Invoke();

    [RelayCommand]
    private void ToggleDetails(AppRow? row)
    {
        if (row is not null)
        {
            row.IsExpanded = !row.IsExpanded;
        }
    }

    [RelayCommand]
    private void OpenInstallFolder(AppRow? row)
    {
        if (row is { HasInstallLocation: true })
        {
            _revealFolder?.Invoke(row.InstallLocation);
        }
    }

    [RelayCommand]
    private void OpenOrphanFolder(OrphanFolderRow? row)
    {
        if (row is not null && !string.IsNullOrWhiteSpace(row.Path))
        {
            _revealFolder?.Invoke(row.Path);
        }
    }

    [RelayCommand]
    private void OpenRelatedPage(RelatedEntryRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.Kind == RelatedEntryKind.ContextMenu)
        {
            _onOpenContextMenu?.Invoke();
        }
        else
        {
            _onOpenStartup?.Invoke();
        }
    }

    [RelayCommand]
    private void DismissDiff()
    {
        _activePreSnapshot = null;
        DiffReport = null;
        DiffAppName = "";
        HasDiffSession = false;
    }

    partial void OnSearchChanged(string value) => ApplyFilter();

    partial void OnSelectedKindFilterChanged(UninstallKindFilter value) => ApplyFilter();

    partial void OnSelectedSortOrderChanged(UninstallSortOrder value) => ApplyFilter();

    private void ApplyFilter()
    {
        var query = Search.Trim();
        var filtered = Rows.Where(r =>
        {
            if (SelectedKindFilter == UninstallKindFilter.Desktop && r.IsStore)
            {
                return false;
            }

            if (SelectedKindFilter == UninstallKindFilter.Store && !r.IsStore)
            {
                return false;
            }

            if (query.Length == 0)
            {
                return true;
            }

            return r.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || r.Publisher.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || r.Version.Contains(query, StringComparison.CurrentCultureIgnoreCase);
        });

        IEnumerable<AppRow> sorted = SelectedSortOrder switch
        {
            UninstallSortOrder.NameAsc => filtered
                .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            UninstallSortOrder.InstallDateDesc => filtered
                .OrderByDescending(r => r.Software?.InstalledOn ?? DateTimeOffset.MinValue)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => filtered
                .OrderByDescending(r => r.Software?.EstimatedBytes ?? (long)(r.App?.SizeGb * 1024 * 1024 * 1024 ?? 0))
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
        };

        Shown = [.. sorted.Select(r => r.Software is { } s ? new AppRow(s, r.Share, r.IconImage) : new AppRow(r.App!, r.Share))];
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(CountText));
    }

    private bool CanUninstall(AppRow? row) => !IsElevated && !IsPreparingUninstall && row is not null && !row.IsProtected;

    [RelayCommand(CanExecute = nameof(CanUninstall))]
    private async Task UninstallAsync(AppRow row)
    {
        if (IsElevated || IsPreparingUninstall || row.IsProtected)
        {
            return;
        }

        if (!IsReal)
        {
            _overlay.Request(new OperationPlan([new PlanEntry(row.App!.Id, ActionKind.Uninstall)]));
            return;
        }

        UninstallPreSnapshot? pre = null;
        if (_diffEngine is not null)
        {
            IsPreparingUninstall = true;
            try
            {
                var target = row.Software!;
                pre = await Task.Run(() => _diffEngine.CapturePreSnapshot(target));
            }
            catch (Exception)
            {
                pre = null;
            }
            finally
            {
                IsPreparingUninstall = false;
            }
        }

        _overlay.RequestUninstall(row.Software!, _executeUninstall!, Load, result => OnUninstallResult(pre, result));
    }

    private void OnUninstallResult(UninstallPreSnapshot? pre, UninstallResult result)
    {
        if (pre is null || result.Status is not UninstallStatus.Launched and not UninstallStatus.Completed)
        {
            return;
        }

        _activePreSnapshot = pre;
        DiffReport = null;
        DiffAppName = pre.TargetApp.Name;
        HasDiffSession = true;

        if (result.Status == UninstallStatus.Completed)
        {
            _ = ScanDiffAsync();
        }
    }

    private bool CanScanDiff() => HasDiffSession && _activePreSnapshot is not null && _diffEngine is not null && !IsDiffScanning;

    [RelayCommand(CanExecute = nameof(CanScanDiff))]
    private async Task ScanDiffAsync()
    {
        if (_activePreSnapshot is not { } snapshot || _diffEngine is null || IsDiffScanning)
        {
            return;
        }

        IsDiffScanning = true;
        try
        {
            var report = await Task.Run(() => _diffEngine.Compare(snapshot));
            if (ReferenceEquals(_activePreSnapshot, snapshot))
            {
                Load();
                DiffReport = report;
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            IsDiffScanning = false;
        }
    }

    private bool CanCleanDiffUserLeftovers() => CanCleanDiffUserLeftoversNow;

    [RelayCommand(CanExecute = nameof(CanCleanDiffUserLeftovers))]
    private void CleanDiffUserLeftovers()
    {
        if (_executeLeftoverRemove is null || DiffReport is not { RemovableUserLeftovers.Count: > 0 } report)
        {
            return;
        }

        _overlay.RequestLeftoverChange(
            report.RemovableUserLeftovers,
            _executeLeftoverRemove,
            () =>
            {
                _onLeftoversChanged?.Invoke();
                _ = ScanDiffAsync();
            });
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExportStatus))]
    public partial string ExportStatusText { get; private set; } = "";

    public bool HasExportStatus => ExportStatusText.Length > 0;

    [RelayCommand]
    private void ExportInstalledList()
    {
        string? tmp = null;
        try
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Markdown (*.md)|*.md|CSV (*.csv)|*.csv|JSON (*.json)|*.json",
                FileName = $"openpcmanager-installed-{DateTimeOffset.Now:yyyyMMdd}.md",
            };
            if (dlg.ShowDialog() != true)
            {
                return;
            }

            var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            string content;
            if (ext == ".json")
            {
                var items = Rows.Select(r => new { r.Name, r.Publisher, r.Version, r.Source, r.SizeText, r.InstallDateText }).ToList();
                content = System.Text.Json.JsonSerializer.Serialize(items, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            }
            else if (ext == ".csv")
            {
                var sb = new System.Text.StringBuilder("Name,Publisher,Version,Source,Size,Installed\r\n");
                foreach (var r in Rows)
                {
                    static string CsvCell(string? s)
                    {
                        var v = s ?? "";
                        var trimmed = v.TrimStart();
                        if (v.Length > 0 && (v[0] is '=' or '+' or '-' or '@' or '\t' or '\r'
                            || (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@')))
                        {
                            v = "'" + v;
                        }

                        return "\"" + v.Replace("\"", "\"\"") + "\"";
                    }

                    sb.AppendLine($"{CsvCell(r.Name)},{CsvCell(r.Publisher)},{CsvCell(r.Version)},{CsvCell(r.Source)},{CsvCell(r.SizeText)},{CsvCell(r.InstallDateText)}");
                }

                content = sb.ToString();
            }
            else
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("# Installed Software");
                sb.AppendLine();
                sb.AppendLine("| Name | Publisher | Version | Source | Size | Installed |");
                sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
                foreach (var r in Rows)
                {
                    static string MdCell(string? s) =>
                        (s ?? "").Replace("\r\n", " ").Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|");

                    sb.AppendLine($"| {MdCell(r.Name)} | {MdCell(r.Publisher)} | {MdCell(r.Version)} | {MdCell(r.Source)} | {MdCell(r.SizeText)} | {MdCell(r.InstallDateText)} |");
                }

                content = sb.ToString();
            }

            tmp = dlg.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, content, new System.Text.UTF8Encoding(false));
            File.Move(tmp, dlg.FileName, overwrite: true);
            tmp = null;
            ExportStatusText = Loc.Format("Uninstall_ExportOk", Path.GetFileName(dlg.FileName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ExportStatusText = Loc.Get("Uninstall_ExportFailed");
        }
        finally
        {
            if (tmp is not null)
            {
                try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
