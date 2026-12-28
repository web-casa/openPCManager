using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Space;

namespace OpenPCManager.App.ViewModels;

public sealed partial class DuplicateFileRow : CheckRow
{
    public DuplicateFileRow(DuplicateFileItem item, string groupId, Action changed)
        : base(
            item.Name,
            item.ParentDirectory,
            Text.Size(item.Bytes),
            [new PlanEntry(item.Id, ActionKind.Clean)],
            isChecked: false,
            changed)
    {
        Item = item;
        GroupId = groupId;
        ModifiedText = item.ModifiedUtc.LocalDateTime.ToString("g");
        OpenLocationAutomationId = "DuplicateFile_Open_" + item.Id;
        OpenLocationName = $"{Loc.Get("Space_Reveal")}: {item.Name}";
        HasExternalHardLinks = item.LinkCount > 1;
    }

    public DuplicateFileItem Item { get; }
    public string GroupId { get; }
    public string ModifiedText { get; }
    public string OpenLocationAutomationId { get; }
    public string OpenLocationName { get; }
    public bool HasExternalHardLinks { get; }

    [ObservableProperty]
    public partial bool IsMarkedKept { get; set; }
}

public sealed partial class DuplicateGroupRow : ObservableObject
{
    public DuplicateGroupRow(DuplicateGroup group, Action onSelectionChanged)
    {
        Group = group;
        Rows = group.Files.Select(f => new DuplicateFileRow(f, group.GroupId, onSelectionChanged)).ToList();
        RepresentativeName = group.Files[0].Name;
        CategoryLabel = Loc.Get("LargeFileCategory_" + group.Category);
        CopiesText = Loc.Format("Duplicates_CopiesChip", group.Files.Count);
        EachSizeText = Loc.Format("Duplicates_EachSize", Text.Size(group.FileBytes));
        WastedSizeText = Loc.Format("Duplicates_WastedSize", Text.Size(group.WastedBytes));
        ShortHashText = "SHA-256: " + group.Sha256Hex[..Math.Min(12, group.Sha256Hex.Length)];
        UpdateCounts();
    }

    public DuplicateGroup Group { get; }
    public IReadOnlyList<DuplicateFileRow> Rows { get; }
    public string RepresentativeName { get; }
    public string CategoryLabel { get; }
    public string CopiesText { get; }
    public string EachSizeText { get; }
    public string WastedSizeText { get; }
    public string ShortHashText { get; }

    [ObservableProperty]
    public partial int SelectedCount { get; private set; }

    [ObservableProperty]
    public partial string SelectedText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsAllSelected { get; private set; }

    public void UpdateCounts()
    {
        var selected = Rows.Count(r => r.IsChecked);
        SelectedCount = selected;
        IsAllSelected = Rows.Count > 0 && selected >= Rows.Count;
        SelectedText = selected > 0 ? Loc.Format("Duplicates_GroupSelected", selected, Rows.Count) : "";
        foreach (var row in Rows)
        {
            row.IsMarkedKept = selected > 0 && !row.IsChecked;
        }
    }
}

/// <summary>
/// ViewModel for the Duplicate Files tab inside the unified Space Analysis page.
/// Files always start unchecked; quick-select helpers and ApprovalGate guarantee at least
/// one copy remains unchecked in every duplicate group.
/// </summary>
public sealed partial class DuplicateFilesViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly Func<string?> _getSelectedRootPath;
    private readonly Func<ApprovedUserFileRecycle, CancellationToken, IProgress<(int, int, string)>, UserFileRecycleSummary>? _executeRecycle;
    private readonly Action<string>? _revealFile;
    private readonly Action? _onRecycled;
    private DuplicateFileSnapshot? _loaded;
    private IReadOnlyList<DuplicateGroupRow> _allGroups = [];
    private bool _suppressSelectionUpdate;

    public DuplicateFilesViewModel(
        DuplicateFileSession session,
        OverlayViewModel overlay,
        Func<string?> getSelectedRootPath,
        Func<ApprovedUserFileRecycle, CancellationToken, IProgress<(int, int, string)>, UserFileRecycleSummary>? executeRecycle = null,
        Action<string>? revealFile = null,
        Action? onRecycled = null)
    {
        Session = session;
        _overlay = overlay;
        _getSelectedRootPath = getSelectedRootPath;
        _executeRecycle = executeRecycle;
        _revealFile = revealFile;
        _onRecycled = onRecycled;

        MinSizeOptions =
        [
            new(100L * 1024, "100 KB"),
            new(1L * 1024 * 1024, "1 MB"),
            new(10L * 1024 * 1024, "10 MB"),
            new(100L * 1024 * 1024, "100 MB"),
        ];
        CategoryOptions =
        [
            new(LargeFileCategory.All, Loc.Get("LargeFileCategory_All")),
            new(LargeFileCategory.Video, Loc.Get("LargeFileCategory_Video")),
            new(LargeFileCategory.Archive, Loc.Get("LargeFileCategory_Archive")),
            new(LargeFileCategory.InstallerImage, Loc.Get("LargeFileCategory_InstallerImage")),
            new(LargeFileCategory.Document, Loc.Get("LargeFileCategory_Document")),
            new(LargeFileCategory.Other, Loc.Get("LargeFileCategory_Other")),
        ];

        if (session.LastMinBytes > 0 && MinSizeOptions.Any(o => o.Value == session.LastMinBytes))
        {
            SelectedMinBytes = session.LastMinBytes;
        }
        else
        {
            SelectedMinBytes = DuplicateFileSession.DefaultMinBytes;
        }

        if (session.Snapshot is { } existing)
        {
            ApplySnapshot(existing);
        }
    }

    public DuplicateFileSession Session { get; }

    public IReadOnlyList<Choice<long>> MinSizeOptions { get; }

    public IReadOnlyList<Choice<LargeFileCategory>> CategoryOptions { get; }

    [ObservableProperty]
    public partial long SelectedMinBytes { get; set; } = DuplicateFileSession.DefaultMinBytes;

    [ObservableProperty]
    public partial LargeFileCategory SelectedCategory { get; set; } = LargeFileCategory.All;

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<DuplicateGroupRow> Shown { get; private set; } = [];

    [ObservableProperty]
    public partial int InvalidGroupCount { get; private set; }

    public bool IsIdle => Session.Phase == SpacePhase.Idle;
    public bool IsScanning => Session.Phase == SpacePhase.Scanning;
    public bool IsFailed => Session.Phase == SpacePhase.Failed;
    public bool HasResult => Session.Phase == SpacePhase.Done && Session.Snapshot is { Groups.Count: > 0 } && MatchesSelectedRoot;
    public bool IsEmpty => Session.Phase == SpacePhase.Done && Session.Snapshot is { Groups.Count: 0 } && MatchesSelectedRoot;
    public bool ShowState => !HasResult;
    public bool CanStart => !IsScanning && !string.IsNullOrWhiteSpace(_getSelectedRootPath());
    public bool CanReveal => _revealFile is not null;
    public bool HasMatches => Shown.Count > 0;
    public bool IsFilteredEmpty => HasResult && Shown.Count == 0;

    private bool MatchesSelectedRoot
    {
        get
        {
            var selected = _getSelectedRootPath();
            var snapRoot = Session.Snapshot?.RootPath;
            return string.IsNullOrWhiteSpace(selected)
                || string.IsNullOrWhiteSpace(snapRoot)
                || string.Equals(selected.TrimEnd('\\'), snapRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool IsProgressIndeterminate =>
        Session.Progress.Stage == DuplicateScanStage.Walking || Session.Progress.CandidatesTotal <= 0;

    public double ProgressPercent =>
        Session.Progress.CandidatesTotal > 0
            ? Math.Clamp(100d * Session.Progress.CandidatesProcessed / Session.Progress.CandidatesTotal, 0, 100)
            : 0;

    private List<DuplicateFileRow> TickedRows =>
        _allGroups.SelectMany(g => g.Rows).Where(r => r.IsChecked).ToList();

    public bool HasSelection => TickedRows.Count > 0;
    public bool HasInvalidGroups => InvalidGroupCount > 0;
    public bool CanRecycle => _executeRecycle is not null && !IsScanning && MatchesSelectedRoot && !HasInvalidGroups && TickedRows.Count > 0;

    public string InvalidGroupsBannerText => HasInvalidGroups
        ? Loc.Format("Duplicates_KeepOneBanner", InvalidGroupCount)
        : "";

    public string ActionText
    {
        get
        {
            if (HasInvalidGroups)
            {
                return Loc.Get("Duplicates_KeepOneViolation");
            }

            var selected = TickedRows;
            return selected.Count > 0
                ? Loc.Format("LargeFiles_RecycleAction", selected.Count, Text.Size(selected.Sum(r => r.Item.Bytes)))
                : Loc.Get("Tick_None");
        }
    }

    public string StartText => Loc.Get(IsIdle ? "Duplicates_Start" : "Duplicates_Again");

    public string Title => Loc.Get(Session.Phase switch
    {
        SpacePhase.Scanning => "Duplicates_RunningTitle",
        SpacePhase.Failed => "LargeFiles_FailedTitle",
        SpacePhase.Done => "Duplicates_EmptyTitle",
        _ => "Duplicates_IdleTitle",
    });

    public string Message => Session.Phase switch
    {
        SpacePhase.Scanning => ProgressText,
        SpacePhase.Failed => Loc.Get("Space_FailedMessage"),
        SpacePhase.Done => WarningText.Length > 0 ? WarningText : Loc.Format("Duplicates_EmptyMessage", Text.Size(Session.LastMinBytes)),
        _ => Loc.Get("Duplicates_IdleMessage"),
    };

    public string ProgressText => Session.Progress.Stage switch
    {
        DuplicateScanStage.PartialHashing => Loc.Format(
            "Duplicates_ProgressPartial",
            Session.Progress.CandidatesProcessed,
            Session.Progress.CandidatesTotal),
        DuplicateScanStage.FullHashing => Loc.Format(
            "Duplicates_ProgressFull",
            Session.Progress.CandidatesProcessed,
            Session.Progress.CandidatesTotal,
            Session.Progress.GroupsFound),
        _ => Loc.Format(
            "Duplicates_ProgressWalking",
            Session.Progress.FoldersScanned,
            Session.Progress.FilesScanned),
    };

    public string TotalWastedText => Session.Snapshot is { } snap ? Text.Size(snap.TotalWastedBytes) : "";

    public string SummaryMetaText => Session.Snapshot is { } snap
        ? Loc.Format("Duplicates_SummaryMeta", snap.TotalGroupCount, snap.TotalDuplicateFileCount, Text.Size(snap.MinBytes))
        : "";

    public string CountText => Shown.Count == _allGroups.Count
        ? Loc.Format("Duplicates_ListCount", Shown.Count)
        : Loc.Format("Duplicates_FilteredCount", Shown.Count, _allGroups.Count);

    public string WarningText => Session.Snapshot?.Status switch
    {
        SpaceScanStatus.Cancelled => Loc.Get("Space_CancelledWarning"),
        SpaceScanStatus.Partial => Loc.Get("Space_PartialWarning"),
        _ => "",
    };

    public bool HasWarning => WarningText.Length > 0;

    public string TruncatedWarningText => Session.Snapshot is { } snap && snap.TotalGroupCount > snap.Groups.Count
        ? Loc.Format("Duplicates_TruncatedNote", snap.Groups.Count, snap.TotalGroupCount)
        : "";

    public bool HasTruncatedWarning => TruncatedWarningText.Length > 0;

    public string SkippedSummaryText
    {
        get
        {
            if (Session.Snapshot is not { } snap)
            {
                return "";
            }

            var parts = new List<string>(5);
            if (snap.SkippedProtectedDirs > 0) parts.Add(Loc.Format("LargeFiles_SkippedProtected", snap.SkippedProtectedDirs));
            if (snap.SkippedLinks > 0) parts.Add(Loc.Format("Space_SkippedLinks", snap.SkippedLinks));
            if (snap.SkippedCloudOnly > 0) parts.Add(Loc.Format("Space_SkippedCloud", snap.SkippedCloudOnly));
            if (snap.SkippedChanged > 0) parts.Add(Loc.Format("Duplicates_SkippedChanged", snap.SkippedChanged));
            if (snap.SkippedInaccessible > 0) parts.Add(Loc.Format("Space_SkippedDenied", snap.SkippedInaccessible));
            return string.Join(" · ", parts);
        }
    }

    public bool HasSkippedSummary => SkippedSummaryText.Length > 0;

    public string HardLinkSummaryText => Session.Snapshot is { HardLinkDuplicates: > 0 } snap
        ? Loc.Format("Duplicates_HardLinksDedup", snap.HardLinkDuplicates)
        : "";

    public bool HasHardLinkSummary => HardLinkSummaryText.Length > 0;

    public void Refresh()
    {
        if (Session.Snapshot is { } snap && !ReferenceEquals(snap, _loaded))
        {
            ApplySnapshot(snap);
        }

        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(IsScanning));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowState));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(IsProgressIndeterminate));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(StartText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(TotalWastedText));
        OnPropertyChanged(nameof(SummaryMetaText));
        OnPropertyChanged(nameof(WarningText));
        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(TruncatedWarningText));
        OnPropertyChanged(nameof(HasTruncatedWarning));
        OnPropertyChanged(nameof(SkippedSummaryText));
        OnPropertyChanged(nameof(HasSkippedSummary));
        OnPropertyChanged(nameof(HardLinkSummaryText));
        OnPropertyChanged(nameof(HasHardLinkSummary));
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(IsFilteredEmpty));
        OnPropertyChanged(nameof(CountText));
        UpdateSelectionState();
        StartCommand.NotifyCanExecuteChanged();
        KeepOldestCommand.NotifyCanExecuteChanged();
        KeepNewestCommand.NotifyCanExecuteChanged();
    }

    public Task StartAt(string rootPath) =>
        string.IsNullOrWhiteSpace(rootPath) ? Task.CompletedTask : Session.StartAsync(rootPath, SelectedMinBytes);

    partial void OnSelectedCategoryChanged(LargeFileCategory value) => ApplyFilter();

    partial void OnSearchChanged(string value) => ApplyFilter();

    private void ApplySnapshot(DuplicateFileSnapshot snap)
    {
        _loaded = snap;
        _allGroups = snap.Groups
            .Select(g => new DuplicateGroupRow(g, OnRowSelectionChanged))
            .ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = Search.Trim();
        IEnumerable<DuplicateGroupRow> filtered = _allGroups;
        if (SelectedCategory != LargeFileCategory.All)
        {
            filtered = filtered.Where(g =>
                g.Group.Category == SelectedCategory
                || g.Group.Files.Any(f => f.Category == SelectedCategory));
        }

        if (query.Length > 0)
        {
            filtered = filtered.Where(g => g.Rows.Any(r =>
                r.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || r.Note.Contains(query, StringComparison.CurrentCultureIgnoreCase)));
        }

        Shown = filtered.ToList();
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(IsFilteredEmpty));
        OnPropertyChanged(nameof(CountText));
        KeepOldestCommand.NotifyCanExecuteChanged();
        KeepNewestCommand.NotifyCanExecuteChanged();
        UpdateSelectionState();
    }

    private void OnRowSelectionChanged()
    {
        if (!_suppressSelectionUpdate)
        {
            UpdateSelectionState();
        }
    }

    private void UpdateSelectionState()
    {
        var invalidGroups = 0;
        foreach (var group in _allGroups)
        {
            group.UpdateCounts();
            if (group.IsAllSelected)
            {
                invalidGroups++;
            }
        }

        InvalidGroupCount = invalidGroups;
        OnPropertyChanged(nameof(HasInvalidGroups));
        OnPropertyChanged(nameof(InvalidGroupsBannerText));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(CanRecycle));
        OnPropertyChanged(nameof(HasSelection));
        RecycleCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
    }

    private void ApplyQuickSelect(bool keepNewest)
    {
        var targetGroups = Shown.Select(g => g.Group).ToList();
        if (targetGroups.Count == 0)
        {
            return;
        }

        var toCheck = keepNewest
            ? DuplicateSelectionPolicy.SelectKeepNewest(targetGroups)
            : DuplicateSelectionPolicy.SelectKeepOldest(targetGroups);

        _suppressSelectionUpdate = true;
        try
        {
            foreach (var group in Shown)
            {
                foreach (var row in group.Rows)
                {
                    row.IsChecked = toCheck.Contains(row.Item.FullPath);
                }
            }
        }
        finally
        {
            _suppressSelectionUpdate = false;
        }

        UpdateSelectionState();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task Start() =>
        _getSelectedRootPath() is { Length: > 0 } root ? Session.StartAsync(root, SelectedMinBytes) : Task.CompletedTask;

    [RelayCommand]
    private void Cancel() => Session.Cancel();

    [RelayCommand(CanExecute = nameof(HasMatches))]
    private void KeepOldest() => ApplyQuickSelect(keepNewest: false);

    [RelayCommand(CanExecute = nameof(HasMatches))]
    private void KeepNewest() => ApplyQuickSelect(keepNewest: true);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ClearSelection()
    {
        _suppressSelectionUpdate = true;
        try
        {
            foreach (var group in _allGroups)
            {
                foreach (var row in group.Rows)
                {
                    row.IsChecked = false;
                }
            }
        }
        finally
        {
            _suppressSelectionUpdate = false;
        }

        UpdateSelectionState();
    }

    [RelayCommand(CanExecute = nameof(CanRecycle))]
    private void Recycle()
    {
        if (_executeRecycle is null || Session.Snapshot is not { } snap || !MatchesSelectedRoot)
        {
            return;
        }

        var selectedPaths = TickedRows
            .Select(r => r.Item.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!DuplicateSelectionPolicy.TryBuildRecycleTargets(snap, selectedPaths, out var targets, out var groupCounts))
        {
            UpdateSelectionState();
            return;
        }

        var keptCopies = DuplicateSelectionPolicy.CollectKeptSiblings(snap, selectedPaths);
        _overlay.RequestUserFileRecycle(
            UserFileRecycleSource.DuplicateFile,
            targets,
            _executeRecycle,
            summary =>
            {
                var recycled = summary.Files
                    .Where(f => f.Outcome == RecycleFileOutcome.Recycled)
                    .Select(f => f.FullPath)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (recycled.Count > 0)
                {
                    Session.RemoveRecycled(recycled);
                    _onRecycled?.Invoke();
                }
            },
            groupCounts,
            keptCopies);
    }

    [RelayCommand]
    private void RevealFile(DuplicateFileRow? row)
    {
        if (row is not null && File.Exists(row.Item.FullPath))
        {
            _revealFile?.Invoke(row.Item.FullPath);
        }
    }
}
