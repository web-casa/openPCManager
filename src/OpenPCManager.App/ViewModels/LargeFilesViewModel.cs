using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Space;

namespace OpenPCManager.App.ViewModels;

public sealed class LargeFileRow : CheckRow
{
    public LargeFileRow(LargeFileItem item, double share, Action changed)
        : base(
            item.Name,
            item.ParentDirectory,
            Text.Size(item.Bytes),
            [new PlanEntry(item.Id, ActionKind.Clean)],
            isChecked: false,
            changed)
    {
        Item = item;
        Share = share;
        CategoryLabel = Loc.Get("LargeFileCategory_" + item.Category);
        ModifiedText = item.ModifiedUtc.LocalDateTime.ToString("d");
        OpenLocationAutomationId = "LargeFile_Open_" + item.Id;
        OpenLocationName = $"{Loc.Get("Space_Reveal")}: {item.Name}";
        HasExternalHardLinks = item.LinkCount > 1;
    }

    public LargeFileItem Item { get; }
    public double Share { get; }
    public string CategoryLabel { get; }
    public string ModifiedText { get; }
    public string OpenLocationAutomationId { get; }
    public string OpenLocationName { get; }
    public bool HasExternalHardLinks { get; }
}

/// <summary>
/// ViewModel for the Large Files tab inside the unified Space Analysis page.
/// Files always start unchecked and move strictly to the Windows Recycle Bin after ApprovalGate confirmation.
/// </summary>
public sealed partial class LargeFilesViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly Func<string?> _getSelectedRootPath;
    private readonly Func<ApprovedUserFileRecycle, CancellationToken, IProgress<(int, int, string)>, UserFileRecycleSummary>? _executeRecycle;
    private readonly Action<string>? _revealFile;
    private readonly Action? _onRecycled;
    private LargeFileSnapshot? _loaded;
    private IReadOnlyList<LargeFileRow> _allRows = [];

    public LargeFilesViewModel(
        LargeFileSession session,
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
            new(50L * 1024 * 1024, "50 MB"),
            new(100L * 1024 * 1024, "100 MB"),
            new(500L * 1024 * 1024, "500 MB"),
            new(1024L * 1024 * 1024, "1 GB"),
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
            SelectedMinBytes = LargeFileSession.DefaultMinBytes;
        }

        if (session.Snapshot is { } existing)
        {
            ApplySnapshot(existing);
        }
    }

    public LargeFileSession Session { get; }

    public IReadOnlyList<Choice<long>> MinSizeOptions { get; }

    public IReadOnlyList<Choice<LargeFileCategory>> CategoryOptions { get; }

    [ObservableProperty]
    public partial long SelectedMinBytes { get; set; } = LargeFileSession.DefaultMinBytes;

    [ObservableProperty]
    public partial LargeFileCategory SelectedCategory { get; set; } = LargeFileCategory.All;

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<LargeFileRow> Shown { get; private set; } = [];

    public bool IsIdle => Session.Phase == SpacePhase.Idle;
    public bool IsScanning => Session.Phase == SpacePhase.Scanning;
    public bool IsFailed => Session.Phase == SpacePhase.Failed;
    public bool HasResult => Session.Phase == SpacePhase.Done && Session.Snapshot is { Items.Count: > 0 } && MatchesSelectedRoot;
    public bool IsEmpty => Session.Phase == SpacePhase.Done && Session.Snapshot is { Items.Count: 0 } && MatchesSelectedRoot;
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

    private List<LargeFileRow> TickedRows => _allRows.Where(r => r.IsChecked).ToList();

    public bool CanRecycle => _executeRecycle is not null && !IsScanning && MatchesSelectedRoot && TickedRows.Count > 0;
    public bool HasSelection => TickedRows.Count > 0;

    public string ActionText => TickedRows.Count > 0
        ? Loc.Format("LargeFiles_RecycleAction", TickedRows.Count, Text.Size(TickedRows.Sum(r => r.Item.Bytes)))
        : Loc.Get("Tick_None");

    public string StartText => Loc.Get(IsIdle ? "LargeFiles_Start" : "LargeFiles_Again");

    public string Title => Loc.Get(Session.Phase switch
    {
        SpacePhase.Scanning => "LargeFiles_RunningTitle",
        SpacePhase.Failed => "LargeFiles_FailedTitle",
        SpacePhase.Done => "LargeFiles_EmptyTitle",
        _ => "LargeFiles_IdleTitle",
    });

    public string Message => Session.Phase switch
    {
        SpacePhase.Scanning => ProgressText,
        SpacePhase.Failed => Loc.Get("Space_FailedMessage"),
        SpacePhase.Done => WarningText.Length > 0 ? WarningText : Loc.Format("LargeFiles_EmptyMessage", Text.Size(Session.LastMinBytes)),
        _ => Loc.Get("LargeFiles_IdleMessage"),
    };

    public string ProgressText => Loc.Format(
        "LargeFiles_Progress",
        Session.Progress.FoldersScanned,
        Session.Progress.FilesScanned,
        Session.Progress.MatchesFound,
        Text.Size(Session.Progress.MatchedBytes));

    public string TotalMatchedText => Session.Snapshot is { } snap ? Text.Size(snap.TotalMatchedBytes) : "";

    public string SummaryMetaText => Session.Snapshot is { } snap
        ? Loc.Format("LargeFiles_SummaryMeta", snap.TotalMatchedCount, Text.Size(snap.MinBytes))
        : "";

    public string CountText => Shown.Count == _allRows.Count
        ? Loc.Format("LargeFiles_ListCount", Shown.Count)
        : Loc.Format("LargeFiles_FilteredCount", Shown.Count, _allRows.Count);

    public string WarningText => Session.Snapshot?.Status switch
    {
        SpaceScanStatus.Cancelled => Loc.Get("Space_CancelledWarning"),
        SpaceScanStatus.Partial => Loc.Get("Space_PartialWarning"),
        _ => "",
    };

    public bool HasWarning => WarningText.Length > 0;

    public string TruncatedWarningText => Session.Snapshot is { } snap && snap.TotalMatchedCount > snap.Items.Count
        ? Loc.Format("LargeFiles_TruncatedNote", snap.Items.Count, snap.TotalMatchedCount)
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

            var parts = new List<string>(4);
            if (snap.SkippedProtectedDirs > 0) parts.Add(Loc.Format("LargeFiles_SkippedProtected", snap.SkippedProtectedDirs));
            if (snap.SkippedLinks > 0) parts.Add(Loc.Format("Space_SkippedLinks", snap.SkippedLinks));
            if (snap.SkippedCloudOnly > 0) parts.Add(Loc.Format("Space_SkippedCloud", snap.SkippedCloudOnly));
            if (snap.SkippedInaccessible > 0) parts.Add(Loc.Format("Space_SkippedDenied", snap.SkippedInaccessible));
            return string.Join(" · ", parts);
        }
    }

    public bool HasSkippedSummary => SkippedSummaryText.Length > 0;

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
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(StartText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(TotalMatchedText));
        OnPropertyChanged(nameof(SummaryMetaText));
        OnPropertyChanged(nameof(WarningText));
        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(TruncatedWarningText));
        OnPropertyChanged(nameof(HasTruncatedWarning));
        OnPropertyChanged(nameof(SkippedSummaryText));
        OnPropertyChanged(nameof(HasSkippedSummary));
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(IsFilteredEmpty));
        OnPropertyChanged(nameof(CountText));
        UpdateSelectionState();
        StartCommand.NotifyCanExecuteChanged();
    }

    public Task StartAt(string rootPath) =>
        string.IsNullOrWhiteSpace(rootPath) ? Task.CompletedTask : Session.StartAsync(rootPath, SelectedMinBytes);

    partial void OnSelectedCategoryChanged(LargeFileCategory value) => ApplyFilter();

    partial void OnSearchChanged(string value) => ApplyFilter();

    private void ApplySnapshot(LargeFileSnapshot snap)
    {
        _loaded = snap;
        var largest = snap.Items.Count > 0 ? (double)snap.Items.Max(i => i.Bytes) : 0;
        _allRows = snap.Items
            .Select(i => new LargeFileRow(i, largest > 0 ? Math.Clamp(i.Bytes / largest, 0, 1) : 0, UpdateSelectionState))
            .ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = Search.Trim();
        IEnumerable<LargeFileRow> filtered = _allRows;
        if (SelectedCategory != LargeFileCategory.All)
        {
            filtered = filtered.Where(r => r.Item.Category == SelectedCategory);
        }

        if (query.Length > 0)
        {
            filtered = filtered.Where(r =>
                r.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || r.Note.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        }

        Shown = filtered.ToList();
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(IsFilteredEmpty));
        OnPropertyChanged(nameof(CountText));
        UpdateSelectionState();
    }

    private void UpdateSelectionState()
    {
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(CanRecycle));
        OnPropertyChanged(nameof(HasSelection));
        RecycleCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task Start() =>
        _getSelectedRootPath() is { Length: > 0 } root ? Session.StartAsync(root, SelectedMinBytes) : Task.CompletedTask;

    [RelayCommand]
    private void Cancel() => Session.Cancel();

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ClearSelection()
    {
        foreach (var row in _allRows)
        {
            row.IsChecked = false;
        }

        UpdateSelectionState();
    }

    [RelayCommand(CanExecute = nameof(CanRecycle))]
    private void Recycle()
    {
        if (_executeRecycle is null || !MatchesSelectedRoot)
        {
            return;
        }

        var selected = TickedRows;
        if (selected.Count == 0)
        {
            return;
        }

        var targets = selected
            .Select(r => new UserFileRecycleTarget(
                r.Item.FullPath, r.Item.Identity, r.Item.Bytes, r.Item.ModifiedUtc))
            .ToList();

        _overlay.RequestUserFileRecycle(
            UserFileRecycleSource.LargeFile,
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
            });
    }

    [RelayCommand]
    private void RevealFile(LargeFileRow? row)
    {
        if (row is not null && File.Exists(row.Item.FullPath))
        {
            _revealFile?.Invoke(row.Item.FullPath);
        }
    }
}
