using System.Globalization;
using System.IO;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Space;

namespace OpenPCManager.App.ViewModels;

public sealed partial class SimilarImageRow : ObservableObject
{
    private readonly Func<SimilarImageRow, bool, bool> _canToggle;
    private readonly Action<SimilarImageRow> _onSelectionChanged;
    private readonly Action<SimilarImageRow> _onBlockedSelect;
    private bool _isChecked;

    public SimilarImageRow(
        ImageHashEntry item,
        string groupId,
        ulong anchorHash,
        Func<SimilarImageRow, bool, bool> canToggle,
        Action<SimilarImageRow> onSelectionChanged,
        Action<SimilarImageRow> onBlockedSelect)
    {
        Item = item;
        GroupId = groupId;
        _canToggle = canToggle;
        _onSelectionChanged = onSelectionChanged;
        _onBlockedSelect = onBlockedSelect;

        var distance = BitOperations.PopCount(anchorHash ^ item.Hash);
        SimilarityPercent = Math.Clamp((int)Math.Round((64 - distance) * 100.0 / 64.0), 0, 100);
        SimilarityText = $"{SimilarityPercent}%";
        SimilarityTone = SimilarityPercent >= 95 ? Tone.Good : SimilarityPercent >= 85 ? Tone.Brand : Tone.Neutral;
        DimensionsText = item.Width > 0 && item.Height > 0 ? $"{item.Width} × {item.Height}" : "—";
        SizeText = Text.Size(item.Bytes);
        ModifiedText = item.ModifiedUtc.LocalDateTime.ToString("g");
        var id = UserFileSafetyPolicy.MakeFileId(item.FullPath);
        AutomationId = "Row_" + id;
        OpenLocationAutomationId = "SimilarImage_Open_" + id;
        OpenLocationName = $"{Loc.Get("Space_Reveal")}: {item.Name}";
    }

    public ImageHashEntry Item { get; }
    public string GroupId { get; }
    public string Title => Item.Name;
    public string Note => Item.ParentDirectory;
    public string FullPath => Item.FullPath;
    public int SimilarityPercent { get; }
    public string SimilarityText { get; }
    public Tone SimilarityTone { get; }
    public string DimensionsText { get; }
    public string SizeText { get; }
    public string ModifiedText { get; }
    public string AutomationId { get; }
    public string OpenLocationAutomationId { get; }
    public string OpenLocationName { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value)
            {
                return;
            }

            if (!_canToggle(this, value))
            {
                OnPropertyChanged(nameof(IsChecked));
                _onBlockedSelect(this);
                return;
            }

            _isChecked = value;
            OnPropertyChanged(nameof(IsChecked));
            _onSelectionChanged(this);
        }
    }

    [ObservableProperty]
    public partial bool IsCheckEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool IsMarkedKept { get; set; }

    internal void SetCheckedInternal(bool value)
    {
        if (_isChecked == value)
        {
            return;
        }

        _isChecked = value;
        OnPropertyChanged(nameof(IsChecked));
    }
}

public sealed partial class SimilarImageGroupRow : ObservableObject
{
    public SimilarImageGroupRow(
        SimilarImageGroup group,
        Func<SimilarImageRow, bool, bool> canToggle,
        Action<SimilarImageRow> onSelectionChanged,
        Action<SimilarImageRow> onBlockedSelect)
    {
        Group = group;
        var anchorHash = ParseAnchorHash(group);
        Rows = group.Images
            .Select(img => new SimilarImageRow(img, group.GroupId, anchorHash, canToggle, onSelectionChanged, onBlockedSelect))
            .ToList();
        RepresentativeName = group.Images[0].Name;
        AlgorithmLabel = group.Algorithm.ToString();
        CopiesText = Loc.Format("SimilarImages_CopiesChip", group.Images.Count);
        TotalSizeText = Text.Size(group.TotalBytes);
        ReclaimableSizeText = Loc.Format("SimilarImages_Reclaimable", Text.Size(group.ReclaimableBytes));
        UpdateCounts();
    }

    public SimilarImageGroup Group { get; }
    public IReadOnlyList<SimilarImageRow> Rows { get; }
    public string RepresentativeName { get; }
    public string AlgorithmLabel { get; }
    public string CopiesText { get; }
    public string TotalSizeText { get; }
    public string ReclaimableSizeText { get; }

    [ObservableProperty]
    public partial int SelectedCount { get; private set; }

    [ObservableProperty]
    public partial string SelectedText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsAllSelected { get; private set; }

    public HashSet<string> GetSelectedPaths() =>
        Rows.Where(r => r.IsChecked)
            .Select(r => r.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public void UpdateCounts()
    {
        var selected = Rows.Count(r => r.IsChecked);
        SelectedCount = selected;
        IsAllSelected = Rows.Count > 0 && selected >= Rows.Count;
        SelectedText = selected > 0 ? Loc.Format("SimilarImages_GroupSelected", selected, Rows.Count) : "";
        var atMax = Rows.Count >= 2 && selected >= Rows.Count - 1;
        foreach (var row in Rows)
        {
            row.IsMarkedKept = selected > 0 && !row.IsChecked;
            // Enforce keeping at least 1 unchecked image per group directly in UI state as well.
            row.IsCheckEnabled = Rows.Count >= 2 && (row.IsChecked || !atMax);
        }
    }

    private static ulong ParseAnchorHash(SimilarImageGroup group)
    {
        var lastDash = group.GroupId.LastIndexOf('-');
        if (lastDash >= 0 && lastDash + 1 < group.GroupId.Length)
        {
            var hex = group.GroupId[(lastDash + 1)..];
            if (ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }

        return group.Images[0].Hash;
    }
}

/// <summary>
/// ViewModel for the Similar Images tab inside the unified Space Analysis page.
/// Mandatory safety invariants: defaults to 0 checked after every scan, always keeps at least
/// 1 unchecked copy per group, and moves files strictly to the Windows Recycle Bin via
/// <see cref="OverlayViewModel.RequestUserFileRecycle"/>.
/// </summary>
public sealed partial class SimilarImagesViewModel : ObservableObject
{
    public const int DefaultMaxHammingDistance = 6;

    private readonly ISimilarImageScanner? _scanner;
    private readonly OverlayViewModel _overlay;
    private readonly Func<string?> _getSelectedRootPath;
    private readonly Func<ApprovedUserFileRecycle, CancellationToken, IProgress<(int, int, string)>, UserFileRecycleSummary>? _executeRecycle;
    private readonly Action<string>? _revealFile;
    private readonly Action? _onRecycled;
    private CancellationTokenSource? _cts;
    private int _scanSeq;
    private IReadOnlyList<SimilarImageGroupRow> _allGroups = [];
    private bool _suppressSelectionUpdate;

    public SimilarImagesViewModel(
        OverlayViewModel overlay,
        Func<string?> getSelectedRootPath,
        ISimilarImageScanner? scanner = null,
        Func<ApprovedUserFileRecycle, CancellationToken, IProgress<(int, int, string)>, UserFileRecycleSummary>? executeRecycle = null,
        Action<string>? revealFile = null,
        Action? onRecycled = null)
    {
        _overlay = overlay;
        _getSelectedRootPath = getSelectedRootPath;
        _scanner = scanner;
        _executeRecycle = executeRecycle;
        _revealFile = revealFile;
        _onRecycled = onRecycled;

        AlgorithmOptions =
        [
            new(ImageHashAlgorithm.DHash, "dHash"),
            new(ImageHashAlgorithm.AHash, "aHash"),
        ];
        ThresholdOptions =
        [
            new(3, Loc.Get("SimilarImages_ThresholdStrict")),
            new(6, Loc.Get("SimilarImages_ThresholdBalanced")),
            new(10, Loc.Get("SimilarImages_ThresholdLoose")),
        ];
    }

    public IReadOnlyList<Choice<ImageHashAlgorithm>> AlgorithmOptions { get; }

    public IReadOnlyList<Choice<int>> ThresholdOptions { get; }

    public SpacePhase Phase { get; private set; } = SpacePhase.Idle;

    public SimilarImageScanResult? Result { get; private set; }

    public SimilarImageScanProgress Progress { get; private set; } = new("", 0, 0, 0);

    public string LastRootPath { get; private set; } = "";

    [ObservableProperty]
    public partial ImageHashAlgorithm SelectedAlgorithm { get; set; } = ImageHashAlgorithm.DHash;

    [ObservableProperty]
    public partial int SelectedMaxDistance { get; set; } = DefaultMaxHammingDistance;

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<SimilarImageGroupRow> Shown { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectionWarning))]
    public partial string SelectionWarningText { get; private set; } = "";

    public bool HasSelectionWarning => SelectionWarningText.Length > 0;

    public bool IsSupported => _scanner is not null;
    public bool IsIdle => Phase == SpacePhase.Idle;
    public bool IsScanning => Phase == SpacePhase.Scanning;
    public bool IsFailed => Phase == SpacePhase.Failed;
    public bool HasResult => Phase == SpacePhase.Done && Result is { Groups.Count: > 0 } && MatchesSelectedRoot;
    public bool IsEmpty => Phase == SpacePhase.Done && Result is { Groups.Count: 0 } && MatchesSelectedRoot;
    public bool ShowState => !HasResult;
    public bool CanStart => _scanner is not null && !IsScanning && !string.IsNullOrWhiteSpace(_getSelectedRootPath());
    public bool CanReveal => _revealFile is not null;
    public bool HasMatches => Shown.Count > 0;
    public bool IsFilteredEmpty => HasResult && Shown.Count == 0;

    private bool MatchesSelectedRoot
    {
        get
        {
            var selected = _getSelectedRootPath();
            var resultRoot = Result?.RootPath;
            return string.IsNullOrWhiteSpace(selected)
                || string.IsNullOrWhiteSpace(resultRoot)
                || string.Equals(selected.TrimEnd('\\'), resultRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
    }

    private List<SimilarImageRow> TickedRows =>
        _allGroups.SelectMany(g => g.Rows).Where(r => r.IsChecked).ToList();

    public bool HasSelection => TickedRows.Count > 0;

    public bool CanRecycle =>
        _executeRecycle is not null
        && !IsScanning
        && MatchesSelectedRoot
        && Result is not null
        && TickedRows.Count > 0
        && SimilarImageSelectionPolicy.ValidateSelection(Result, GetSelectedPaths(), out _);

    public string ActionText
    {
        get
        {
            var selected = TickedRows;
            return selected.Count > 0
                ? Loc.Format("LargeFiles_RecycleAction", selected.Count, Text.Size(selected.Sum(r => r.Item.Bytes)))
                : Loc.Get("Tick_None");
        }
    }

    public string StartText => Loc.Get(IsIdle ? "SimilarImages_Start" : "SimilarImages_Again");

    public string Title => Loc.Get(Phase switch
    {
        SpacePhase.Scanning => "SimilarImages_RunningTitle",
        SpacePhase.Failed => "LargeFiles_FailedTitle",
        SpacePhase.Done => "SimilarImages_EmptyTitle",
        _ => "SimilarImages_IdleTitle",
    });

    public string Message => Phase switch
    {
        SpacePhase.Scanning => ProgressText,
        SpacePhase.Failed => Loc.Get("Space_FailedMessage"),
        SpacePhase.Done => WarningText.Length > 0 ? WarningText : Loc.Get("SimilarImages_EmptyMessage"),
        _ => Loc.Get("SimilarImages_IdleMessage"),
    };

    public string ProgressText => Loc.Format(
        "SimilarImages_Progress",
        Progress.FilesScanned,
        Progress.ImagesHashed);

    public string TotalReclaimableText => Result is { } res
        ? Text.Size(res.Groups.Sum(g => g.ReclaimableBytes))
        : "";

    public string SummaryMetaText => Result is { } res
        ? Loc.Format("SimilarImages_SummaryMeta", res.TotalGroupCount, res.ImagesHashed, res.Algorithm)
        : "";

    public string CountText => Shown.Count == _allGroups.Count
        ? Loc.Format("SimilarImages_ListCount", Shown.Count)
        : Loc.Format("Duplicates_FilteredCount", Shown.Count, _allGroups.Count);

    public string WarningText => Result?.Status switch
    {
        SpaceScanStatus.Cancelled => Loc.Get("Space_CancelledWarning"),
        SpaceScanStatus.Partial => Loc.Get("Space_PartialWarning"),
        _ => "",
    };

    public bool HasWarning => WarningText.Length > 0;

    public string TruncatedWarningText => Result is { } res && (res.TotalGroupCount > res.Groups.Count || res.HitMaxFilesCap)
        ? Loc.Format("SimilarImages_TruncatedNote", res.Groups.Count, res.TotalGroupCount)
        : "";

    public bool HasTruncatedWarning => TruncatedWarningText.Length > 0;

    public string SkippedSummaryText
    {
        get
        {
            if (Result is not { } res)
            {
                return "";
            }

            var parts = new List<string>(5);
            if (res.SkippedProtectedDirs > 0) parts.Add(Loc.Format("LargeFiles_SkippedProtected", res.SkippedProtectedDirs));
            if (res.SkippedLinks > 0) parts.Add(Loc.Format("Space_SkippedLinks", res.SkippedLinks));
            if (res.SkippedCloudOnly > 0) parts.Add(Loc.Format("Space_SkippedCloud", res.SkippedCloudOnly));
            if (res.SkippedUnsupported > 0) parts.Add(Loc.Format("SimilarImages_SkippedUnsupported", res.SkippedUnsupported));
            if (res.SkippedInaccessible > 0) parts.Add(Loc.Format("Space_SkippedDenied", res.SkippedInaccessible));
            return string.Join(" · ", parts);
        }
    }

    public bool HasSkippedSummary => SkippedSummaryText.Length > 0;

    public event Action? Changed;

    public void Refresh()
    {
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
        OnPropertyChanged(nameof(TotalReclaimableText));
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
        KeepBestCommand.NotifyCanExecuteChanged();
    }

    public async Task StartAt(string rootPath)
    {
        if (_scanner is null || IsScanning || string.IsNullOrWhiteSpace(rootPath))
        {
            return;
        }

        var seq = Interlocked.Increment(ref _scanSeq);
        using var cts = new CancellationTokenSource();
        _cts = cts;
        LastRootPath = rootPath;
        Phase = SpacePhase.Scanning;
        Progress = new(rootPath, 0, 0, 0);
        SelectionWarningText = "";
        Refresh();
        Changed?.Invoke();

        var lastNotifyTick = Environment.TickCount64;
        var progress = new Progress<SimilarImageScanProgress>(report =>
        {
            if (seq == Volatile.Read(ref _scanSeq) && Phase == SpacePhase.Scanning)
            {
                Progress = report;
                var now = Environment.TickCount64;
                if (now - lastNotifyTick >= 200)
                {
                    lastNotifyTick = now;
                    OnPropertyChanged(nameof(ProgressText));
                    OnPropertyChanged(nameof(Message));
                    Changed?.Invoke();
                }
            }
        });

        var options = new SimilarImageScanOptions(SelectedAlgorithm, SelectedMaxDistance);
        var scanner = _scanner;

        try
        {
            var result = await Task.Run(() => scanner.Scan(rootPath, options, cts.Token, progress), cts.Token);
            if (seq != Volatile.Read(ref _scanSeq))
            {
                return;
            }

            ApplyResult(result);
            Phase = result.Status == SpaceScanStatus.Failed ? SpacePhase.Failed : SpacePhase.Done;
        }
        catch (OperationCanceledException)
        {
            if (seq != Volatile.Read(ref _scanSeq))
            {
                return;
            }

            Result = new SimilarImageScanResult(
                rootPath, options.Algorithm, options.MaxHammingDistance,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SpaceScanStatus.Cancelled,
                [], 0, Progress.ImagesHashed, 0, 0, 0, 0, 0, HitMaxFilesCap: false);
            _allGroups = [];
            Shown = [];
            Phase = SpacePhase.Done;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (seq != Volatile.Read(ref _scanSeq))
            {
                return;
            }

            Phase = SpacePhase.Failed;
        }
        finally
        {
            if (seq == Volatile.Read(ref _scanSeq))
            {
                _cts = null;
            }
        }

        Refresh();
        Changed?.Invoke();
    }

    partial void OnSearchChanged(string value) => ApplyFilter();

    private void ApplyResult(SimilarImageScanResult result)
    {
        Result = result;
        SelectionWarningText = "";
        // Safety invariant: always start with 0 checked after every scan.
        _ = SimilarImageSelectionPolicy.GetDefaultCheckedPaths(result);
        _allGroups = result.Groups
            .Select(g => new SimilarImageGroupRow(g, CanToggleRow, OnRowSelectionChanged, OnRowBlockedSelect))
            .ToList();
        ApplyFilter();
    }

    private bool CanToggleRow(SimilarImageRow row, bool isSelecting)
    {
        var groupRow = _allGroups.FirstOrDefault(g => string.Equals(g.Group.GroupId, row.GroupId, StringComparison.Ordinal));
        if (groupRow is null)
        {
            return false;
        }

        return SimilarImageSelectionPolicy.CanToggleSelection(
            groupRow.Group,
            groupRow.GetSelectedPaths(),
            row.FullPath,
            isSelecting);
    }

    private void OnRowBlockedSelect(SimilarImageRow row)
    {
        SelectionWarningText = Loc.Get("SimilarImages_KeepOneBanner");
        UpdateSelectionState();
    }

    private void OnRowSelectionChanged(SimilarImageRow row)
    {
        if (_suppressSelectionUpdate)
        {
            return;
        }

        SelectionWarningText = "";
        UpdateSelectionState();
    }

    private void ApplyFilter()
    {
        var query = Search.Trim();
        IEnumerable<SimilarImageGroupRow> filtered = _allGroups;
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
        KeepBestCommand.NotifyCanExecuteChanged();
        UpdateSelectionState();
    }

    private HashSet<string> GetSelectedPaths() =>
        _allGroups.SelectMany(g => g.Rows)
            .Where(r => r.IsChecked)
            .Select(r => r.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void UpdateSelectionState()
    {
        foreach (var group in _allGroups)
        {
            group.UpdateCounts();
        }

        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(CanRecycle));
        OnPropertyChanged(nameof(HasSelection));
        RecycleCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
    }

    private void RemoveRecycled(IReadOnlySet<string> recycledPaths)
    {
        if (Result is not { } res || recycledPaths.Count == 0)
        {
            return;
        }

        var updated = new List<SimilarImageGroup>(res.Groups.Count);
        var removedGroups = 0;
        var anyChanged = false;

        foreach (var group in res.Groups)
        {
            var remaining = group.Images.Where(i => !recycledPaths.Contains(i.FullPath)).ToList();
            if (remaining.Count == group.Images.Count)
            {
                updated.Add(group);
                continue;
            }

            anyChanged = true;
            if (remaining.Count < 2)
            {
                removedGroups++;
            }
            else
            {
                updated.Add(group with { Images = remaining });
            }
        }

        if (!anyChanged)
        {
            return;
        }

        var next = res with
        {
            Groups = updated,
            TotalGroupCount = Math.Max(updated.Count, res.TotalGroupCount - removedGroups),
        };
        ApplyResult(next);
        Refresh();
        Changed?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task Start() =>
        _getSelectedRootPath() is { Length: > 0 } root ? StartAt(root) : Task.CompletedTask;

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand(CanExecute = nameof(HasMatches))]
    private void KeepBest()
    {
        var selected = SimilarImageSelectionPolicy.SelectKeepBest(Shown.Select(g => g.Group));
        _suppressSelectionUpdate = true;
        try
        {
            foreach (var group in Shown)
            {
                foreach (var row in group.Rows)
                {
                    row.SetCheckedInternal(selected.Contains(row.FullPath));
                }
            }
        }
        finally
        {
            _suppressSelectionUpdate = false;
        }

        SelectionWarningText = "";
        UpdateSelectionState();
    }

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
                    row.SetCheckedInternal(false);
                }
            }
        }
        finally
        {
            _suppressSelectionUpdate = false;
        }

        SelectionWarningText = "";
        UpdateSelectionState();
    }

    [RelayCommand(CanExecute = nameof(CanRecycle))]
    private void Recycle()
    {
        if (_executeRecycle is null || Result is not { } res || !MatchesSelectedRoot)
        {
            return;
        }

        var selectedPaths = GetSelectedPaths();
        if (!SimilarImageSelectionPolicy.ValidateSelection(res, selectedPaths, out _))
        {
            SelectionWarningText = Loc.Get("SimilarImages_KeepOneBanner");
            UpdateSelectionState();
            return;
        }

        var targets = new List<UserFileRecycleTarget>(selectedPaths.Count);
        var groupCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var keptCopies = new List<UserFileRecycleTarget>();

        foreach (var group in res.Groups)
        {
            var groupSelected = group.Images.Where(i => selectedPaths.Contains(i.FullPath)).ToList();
            if (groupSelected.Count == 0)
            {
                continue;
            }

            // Defense-in-depth: never permit recycling all images in a group.
            if (group.Images.Count < 2 || groupSelected.Count >= group.Images.Count)
            {
                SelectionWarningText = Loc.Get("SimilarImages_KeepOneBanner");
                UpdateSelectionState();
                return;
            }

            groupCounts[group.GroupId] = group.Images.Count;
            foreach (var item in groupSelected)
            {
                targets.Add(new UserFileRecycleTarget(item.FullPath, item.Identity, item.Bytes, item.ModifiedUtc, group.GroupId));
            }

            foreach (var kept in group.Images.Where(i => !selectedPaths.Contains(i.FullPath)))
            {
                keptCopies.Add(new UserFileRecycleTarget(kept.FullPath, kept.Identity, kept.Bytes, kept.ModifiedUtc, group.GroupId));
            }
        }

        if (targets.Count == 0)
        {
            return;
        }

        // Uses DuplicateFile source so ApprovalGate and UserFileRecycleEngine independently verify >= 1 kept sibling.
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
                    RemoveRecycled(recycled);
                    _onRecycled?.Invoke();
                }
            },
            groupCounts,
            keptCopies);
    }

    [RelayCommand]
    private void RevealFile(SimilarImageRow? row)
    {
        if (row is not null && File.Exists(row.FullPath))
        {
            _revealFile?.Invoke(row.FullPath);
        }
    }
}
