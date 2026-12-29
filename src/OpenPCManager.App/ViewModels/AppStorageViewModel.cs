using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Space;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.App.ViewModels;

public enum AppStorageKindFilter { All, Desktop, Store }

public enum AppStorageSortOrder { TotalDesc, CacheDesc, UserDataDesc, InstallDesc, NameAsc }

public sealed record AppStorageFilterChoice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record AppStorageLocationRow(
    string Path,
    string BucketLabel,
    string SizeText,
    string OwnershipLabel,
    string MeasurementLabel,
    string CoverageLabel,
    string BasisLabel,
    bool CanReveal);

public sealed partial class AppStorageRow : ObservableObject
{
    public AppStorageRow(AppStorageEntry entry, long maxMeasuredBytes, bool canReveal)
    {
        Entry = entry;
        Name = entry.Name;
        var kindText = Loc.Get(entry.Kind == AppInstallKind.Store ? "Uninstall_Store" : "Uninstall_Desktop");
        var parts = new List<string> { kindText };
        if (!string.IsNullOrWhiteSpace(entry.Publisher))
        {
            parts.Add(entry.Publisher);
        }

        if (!string.IsNullOrWhiteSpace(entry.Version))
        {
            parts.Add($"v{entry.Version}");
        }

        Subtitle = string.Join(" · ", parts);
        TotalText = entry.MeasuredTotalBytes > 0
            ? Text.Size(entry.MeasuredTotalBytes)
            : entry.RegistryEstimatedBytes is { } est and > 0
                ? $"~{Text.Size(est)}"
                : Loc.Get("AppStorage_Unknown");

        InstallText = entry.Install.Kind switch
        {
            SizeMeasurementKind.Measured => Text.Size(entry.Install.Bytes ?? 0),
            SizeMeasurementKind.Partial => $"~{Text.Size(entry.Install.Bytes ?? 0)}",
            SizeMeasurementKind.RegistryEstimate => $"~{Text.Size(entry.Install.Bytes ?? 0)}",
            _ => Loc.Get("AppStorage_Unknown"),
        };
        CacheText = Text.Size(entry.CacheBytes);
        UserDataText = Text.Size(entry.UserDataBytes);
        SharedText = Text.Size(entry.SharedBytes);
        HasShared = entry.SharedBytes > 0;
        SharedInlineText = HasShared ? Loc.Format("AppStorage_SharedInline", SharedText) : "";

        var denom = Math.Max(1L, maxMeasuredBytes);
        var installMeasured = entry.Install.Kind is SizeMeasurementKind.Measured or SizeMeasurementKind.Partial
            ? entry.Install.Bytes ?? 0
            : 0;
        InstallShare = Math.Clamp((double)installMeasured / denom, 0, 1);
        CacheShare = Math.Clamp((double)entry.CacheBytes / denom, 0, 1 - InstallShare);
        UserDataShare = Math.Clamp((double)entry.UserDataBytes / denom, 0, 1 - InstallShare - CacheShare);

        (BadgeText, BadgeTone) = entry.Coverage switch
        {
            ScanCoverage.Unreadable => (Loc.Get("AppStorage_Badge_Unmatched"), Tone.Neutral),
            ScanCoverage.Partial => (Loc.Get("AppStorage_Badge_Partial"), Tone.Warn),
            _ when entry.Ownership == OwnershipConfidence.Verified => (Loc.Get("AppStorage_Badge_Verified"), Tone.Good),
            _ when entry.Ownership == OwnershipConfidence.High => (Loc.Get("AppStorage_Badge_High"), Tone.Brand),
            _ => (Loc.Get("AppStorage_Badge_Ambiguous"), Tone.Warn),
        };

        Locations = entry.Locations
            .Select(l => new AppStorageLocationRow(
                Path: l.Path,
                BucketLabel: Loc.Get("AppStorage_Bucket_" + l.Bucket),
                SizeText: Text.Size(l.Bytes),
                OwnershipLabel: Loc.Get("AppStorage_Own_" + l.Ownership),
                MeasurementLabel: Loc.Get("AppStorage_Meas_" + l.Measurement),
                CoverageLabel: Loc.Get("AppStorage_Cov_" + l.Coverage),
                BasisLabel: l.BasisKey,
                CanReveal: canReveal))
            .ToList();
        HasLocations = Locations.Count > 0;
    }

    public AppStorageEntry Entry { get; }
    public string Name { get; }
    public string Subtitle { get; }
    public string TotalText { get; }
    public string InstallText { get; }
    public string CacheText { get; }
    public string UserDataText { get; }
    public string SharedText { get; }
    public string SharedInlineText { get; }
    public bool HasShared { get; }
    public double InstallShare { get; }
    public double CacheShare { get; }
    public double UserDataShare { get; }
    public string BadgeText { get; }
    public Tone BadgeTone { get; }
    public IReadOnlyList<AppStorageLocationRow> Locations { get; }
    public bool HasLocations { get; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }
}

/// <summary>Sub-ViewModel for the read-only App Storage Footprint tab inside <c>SpaceViewModel</c>.</summary>
public sealed partial class AppStorageViewModel : ObservableObject
{
    private readonly AppStorageSession _session;
    private readonly SynchronizationContext? _uiContext;
    private readonly Action<string>? _revealFolder;
    private readonly Func<string, bool>? _validateRevealPath;
    private readonly Action _openCleanup;
    private readonly Action _openUninstall;
    private List<AppStorageEntry> _allEntries = [];
    private bool _detached;

    public AppStorageViewModel(
        AppStorageSession session,
        Action openCleanup,
        Action openUninstall,
        Action<string>? revealFolder = null,
        Func<string, bool>? validateRevealPath = null)
    {
        _session = session;
        _uiContext = SynchronizationContext.Current;
        _openCleanup = openCleanup;
        _openUninstall = openUninstall;
        _revealFolder = revealFolder;
        _validateRevealPath = validateRevealPath;

        KindFilters =
        [
            new(AppStorageKindFilter.All, Loc.Get("Uninstall_FilterAll")),
            new(AppStorageKindFilter.Desktop, Loc.Get("Uninstall_Desktop")),
            new(AppStorageKindFilter.Store, Loc.Get("Uninstall_Store")),
        ];
        SortOrders =
        [
            new(AppStorageSortOrder.TotalDesc, Loc.Get("AppStorage_Sort_Total")),
            new(AppStorageSortOrder.CacheDesc, Loc.Get("AppStorage_Sort_Cache")),
            new(AppStorageSortOrder.UserDataDesc, Loc.Get("AppStorage_Sort_UserData")),
            new(AppStorageSortOrder.InstallDesc, Loc.Get("AppStorage_Sort_Install")),
            new(AppStorageSortOrder.NameAsc, Loc.Get("Uninstall_SortName")),
        ];

        _session.Changed += OnSessionChanged;
        ApplyState();
    }

    public AppStorageSession Session => _session;

    public IReadOnlyList<AppStorageFilterChoice<AppStorageKindFilter>> KindFilters { get; }

    public IReadOnlyList<AppStorageFilterChoice<AppStorageSortOrder>> SortOrders { get; }

    public ObservableCollection<AppStorageRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(ShowState))]
    public partial bool IsScanning { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowState))]
    public partial bool HasResult { get; private set; }

    public bool CanStart => !IsScanning;
    public bool ShowState => !HasResult || IsScanning;

    [ObservableProperty]
    public partial string StateTitle { get; private set; } = "";

    [ObservableProperty]
    public partial string StateMessage { get; private set; } = "";

    [ObservableProperty]
    public partial string StartButtonText { get; private set; } = "";

    [ObservableProperty]
    public partial string ProgressText { get; private set; } = "";

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    partial void OnSearchTextChanged(string value) => ApplyFilterAndSort();

    [ObservableProperty]
    public partial AppStorageKindFilter SelectedKindFilter { get; set; } = AppStorageKindFilter.All;

    partial void OnSelectedKindFilterChanged(AppStorageKindFilter value) => ApplyFilterAndSort();

    [ObservableProperty]
    public partial AppStorageSortOrder SelectedSortOrder { get; set; } = AppStorageSortOrder.TotalDesc;

    partial void OnSelectedSortOrderChanged(AppStorageSortOrder value) => ApplyFilterAndSort();

    [ObservableProperty]
    public partial string MatchedKpiText { get; private set; } = "—";

    [ObservableProperty]
    public partial string InstallKpiText { get; private set; } = "—";

    [ObservableProperty]
    public partial string InstallEstimateNote { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasInstallEstimateNote { get; private set; }

    [ObservableProperty]
    public partial string CacheKpiText { get; private set; } = "—";

    [ObservableProperty]
    public partial string UserDataKpiText { get; private set; } = "—";

    [ObservableProperty]
    public partial bool HasWarning { get; private set; }

    [ObservableProperty]
    public partial string WarningText { get; private set; } = "";

    [ObservableProperty]
    public partial string CountSummaryText { get; private set; } = "";

    [RelayCommand]
    public Task StartAsync() => _session.StartAsync();

    [RelayCommand]
    private void Cancel() => _session.Cancel();

    [RelayCommand]
    private void ToggleExpand(AppStorageRow? row)
    {
        if (row is not null)
        {
            row.IsExpanded = !row.IsExpanded;
        }
    }

    [RelayCommand]
    private void RevealLocation(AppStorageLocationRow? loc)
    {
        if (loc is null || _revealFolder is null)
        {
            return;
        }

        if (_validateRevealPath is not null && !_validateRevealPath(loc.Path))
        {
            return;
        }

        _revealFolder(loc.Path);
    }

    [RelayCommand]
    private void OpenCleanup() => _openCleanup();

    [RelayCommand]
    private void OpenUninstall() => _openUninstall();

    /// <summary>Compact aggregate-only summary for Diagnostics Wizard (contains NO app names or paths).</summary>
    public (string Status, int AppCount, long MeasuredBytes, long CacheBytes, bool Partial) GetDiagnosticSummary()
    {
        var snap = _session.Snapshot;
        if (snap is null)
        {
            return ("NotScanned", 0, 0, 0, false);
        }

        return (snap.Partial ? "Partial" : "Available", snap.MatchedAppCount, snap.TotalMeasuredBytes, snap.TotalCacheBytes, snap.Partial);
    }

    public void Detach()
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        _session.Changed -= OnSessionChanged;
    }

    private void OnSessionChanged()
    {
        if (_detached)
        {
            return;
        }

        if (_uiContext is not null && SynchronizationContext.Current != _uiContext)
        {
            _uiContext.Post(_ =>
            {
                if (!_detached)
                {
                    ApplyState();
                }
            }, null);
        }
        else
        {
            ApplyState();
        }
    }

    private void ApplyState()
    {
        IsScanning = _session.Phase == AppStorageSessionPhase.Scanning;
        if (IsScanning)
        {
            ProgressText = _session.TotalCount > 0
                ? Loc.Format("AppStorage_Progress", _session.DoneCount, _session.TotalCount, _session.CurrentAppName)
                : Loc.Get("AppStorage_Scanning");
            StateTitle = Loc.Get("AppStorage_ScanningTitle");
            StateMessage = ProgressText;
            StartButtonText = Loc.Get("Space_Cancel");
            return;
        }

        ProgressText = "";
        var snap = _session.Snapshot;
        if (snap is null)
        {
            HasResult = false;
            StateTitle = _session.Phase == AppStorageSessionPhase.Failed
                ? Loc.Get("AppStorage_FailedTitle")
                : _session.Phase == AppStorageSessionPhase.Cancelled
                    ? Loc.Get("AppStorage_CancelledTitle")
                    : Loc.Get("AppStorage_ReadyTitle");
            StateMessage = _session.Phase == AppStorageSessionPhase.Failed
                ? (_session.ErrorMessage ?? Loc.Get("AppStorage_ReadyDesc"))
                : Loc.Get("AppStorage_ReadyDesc");
            StartButtonText = Loc.Get("AppStorage_Start");
            return;
        }

        HasResult = true;
        StartButtonText = Loc.Get("AppStorage_Rescan");
        MatchedKpiText = $"{snap.MatchedAppCount} / {snap.TotalAppCount}";
        InstallKpiText = Text.Size(snap.TotalInstallMeasuredBytes);
        HasInstallEstimateNote = snap.TotalRegistryEstimatedBytes > 0 || snap.UnknownInstallCount > 0;
        InstallEstimateNote = HasInstallEstimateNote
            ? Loc.Format("AppStorage_EstNote", Text.Size(snap.TotalRegistryEstimatedBytes), snap.UnknownInstallCount)
            : "";
        CacheKpiText = Text.Size(snap.TotalCacheBytes);
        UserDataKpiText = Text.Size(snap.TotalUserDataBytes);

        if (snap.Partial || snap.TotalSharedBytes > 0)
        {
            var notes = new List<string>();
            if (snap.Partial)
            {
                notes.Add(Loc.Get("AppStorage_PartialNote"));
            }

            if (snap.TotalSharedBytes > 0)
            {
                notes.Add(Loc.Format("AppStorage_SharedNote", Text.Size(snap.TotalSharedBytes)));
            }

            WarningText = string.Join(" · ", notes);
            HasWarning = true;
        }
        else
        {
            WarningText = "";
            HasWarning = false;
        }

        _allEntries = snap.Apps.ToList();
        ApplyFilterAndSort();
    }

    private void ApplyFilterAndSort()
    {
        IEnumerable<AppStorageEntry> query = _allEntries;
        if (SelectedKindFilter == AppStorageKindFilter.Desktop)
        {
            query = query.Where(e => e.Kind == AppInstallKind.Desktop);
        }
        else if (SelectedKindFilter == AppStorageKindFilter.Store)
        {
            query = query.Where(e => e.Kind == AppInstallKind.Store);
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var needle = SearchText.Trim();
            query = query.Where(e =>
                e.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || e.Publisher.Contains(needle, StringComparison.OrdinalIgnoreCase));
        }

        query = SelectedSortOrder switch
        {
            AppStorageSortOrder.CacheDesc => query.OrderByDescending(e => e.CacheBytes).ThenByDescending(e => e.MeasuredTotalBytes),
            AppStorageSortOrder.UserDataDesc => query.OrderByDescending(e => e.UserDataBytes).ThenByDescending(e => e.MeasuredTotalBytes),
            AppStorageSortOrder.InstallDesc => query.OrderByDescending(e => e.Install.Bytes ?? 0),
            AppStorageSortOrder.NameAsc => query.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => query.OrderByDescending(e => e.MeasuredTotalBytes).ThenByDescending(e => e.RegistryEstimatedBytes ?? 0),
        };

        var filtered = query.ToList();
        var maxMeasured = filtered.Count > 0 ? Math.Max(1L, filtered.Max(e => e.MeasuredTotalBytes)) : 1L;
        var canReveal = _revealFolder is not null;

        Rows.Clear();
        foreach (var entry in filtered)
        {
            Rows.Add(new AppStorageRow(entry, maxMeasured, canReveal));
        }

        CountSummaryText = Loc.Format("AppStorage_RowCount", filtered.Count, _allEntries.Count);
    }
}
