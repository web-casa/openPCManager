using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using OpenPCManager.Core.Tidy;

namespace OpenPCManager.App.ViewModels;

public enum TidyTab
{
    EmptyDirectories,
    BrokenShortcuts,
}

public sealed partial class TidyRowItem(TidyCandidate candidate) : ObservableObject
{
    public TidyCandidate Candidate { get; } = candidate;
    public string Id => Candidate.Id;
    public TidyItemKind Kind => Candidate.Kind;
    public string Name => Candidate.Name;
    public string FullPath => Candidate.FullPath;
    public string ParentDirectory => Candidate.ParentDirectory;
    public string TargetHint => Candidate.BrokenTargetHint ?? "";
    public bool HasTargetHint => TargetHint.Length > 0;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public override string ToString() => $"{Name} ({ParentDirectory})";
}

/// <summary>
/// ViewModel for scanning and safely recycling strictly empty leaf directories and broken local
/// <c>.lnk</c> shortcuts. Defaults to 0 items selected; every removal routes through ApprovalGate
/// and moves strictly to the Windows Recycle Bin.
/// </summary>
public sealed partial class TidyViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly TidyScanner? _scanner;
    private readonly IFileReader? _fileReader;
    private readonly Func<ApprovedTidyRecycle, CancellationToken, IProgress<(int, int, string)>, TidyRecycleSummary>? _executeRecycle;
    private readonly Func<string?>? _pickFolder;
    private readonly IReadOnlyList<string> _defaultShortcutRoots;
    private readonly Action _backToHub;
    private readonly Action<string>? _revealFolder;

    private List<TidyRowItem> _emptyDirRows = [];
    private List<TidyRowItem> _brokenShortcutRows = [];
    private int _scanSeq;

    public TidyViewModel(
        OverlayViewModel overlay,
        TidyScanner? scanner = null,
        IFileReader? fileReader = null,
        Func<ApprovedTidyRecycle, CancellationToken, IProgress<(int, int, string)>, TidyRecycleSummary>? executeRecycle = null,
        Func<string?>? pickFolder = null,
        IReadOnlyList<string>? defaultShortcutRoots = null,
        Action? backToHub = null,
        Action<string>? revealFolder = null,
        string? defaultEmptyDirRoot = null)
    {
        _overlay = overlay;
        _scanner = scanner;
        _fileReader = fileReader;
        _executeRecycle = executeRecycle;
        _pickFolder = pickFolder;
        _defaultShortcutRoots = defaultShortcutRoots ?? [];
        _backToHub = backToHub ?? (() => { });
        _revealFolder = revealFolder;
        EmptyDirRoot = defaultEmptyDirRoot ?? "";
        ShortcutRootsSummary = _defaultShortcutRoots.Count > 0
            ? string.Join("  ·  ", _defaultShortcutRoots.Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)))
            : Loc.Get("Tidy_NoShortcutRoots");
    }

    public bool IsSupported => _scanner is not null;
    public bool CanRecycle => _executeRecycle is not null && SelectedCount > 0 && !IsScanning;
    public bool CanPickFolder => _pickFolder is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptyDirsTab))]
    [NotifyPropertyChangedFor(nameof(IsBrokenShortcutsTab))]
    public partial TidyTab SelectedTab { get; set; } = TidyTab.EmptyDirectories;

    public bool IsEmptyDirsTab => SelectedTab == TidyTab.EmptyDirectories;
    public bool IsBrokenShortcutsTab => SelectedTab == TidyTab.BrokenShortcuts;

    partial void OnSelectedTabChanged(TidyTab value) => ApplyFilter();

    [ObservableProperty]
    public partial string EmptyDirRoot { get; set; } = "";

    [ObservableProperty]
    public partial string ShortcutRootsSummary { get; private set; } = "";

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecycleSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    public partial bool IsScanning { get; private set; }

    [ObservableProperty]
    public partial int EmptyDirCount { get; private set; }

    [ObservableProperty]
    public partial int BrokenShortcutCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRecycle))]
    [NotifyCanExecuteChangedFor(nameof(RecycleSelectedCommand))]
    public partial int SelectedCount { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasScannedCurrentTab { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItems))]
    public partial IReadOnlyList<TidyRowItem> Items { get; private set; } = [];

    public bool HasItems => Items.Count > 0;

    [RelayCommand]
    private void BackToHub() => _backToHub();

    [RelayCommand]
    private void SelectTab(TidyTab tab) => SelectedTab = tab;

    [RelayCommand]
    private void PickFolder()
    {
        if (_pickFolder?.Invoke() is { } picked && !string.IsNullOrWhiteSpace(picked))
        {
            EmptyDirRoot = picked;
        }
    }

    [RelayCommand]
    private void RevealItem(TidyRowItem? row)
    {
        if (row is not null && !string.IsNullOrEmpty(row.ParentDirectory))
        {
            _revealFolder?.Invoke(row.ParentDirectory);
        }
    }

    [RelayCommand]
    private void SelectAllVisible()
    {
        foreach (var row in Items)
        {
            row.IsSelected = true;
        }

        UpdateSelectedCount();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var row in CurrentList())
        {
            row.IsSelected = false;
        }

        UpdateSelectedCount();
    }

    private bool CanScan() => _scanner is not null && !IsScanning;

    [RelayCommand(CanExecute = nameof(CanScan))]
    public async Task ScanAsync()
    {
        if (_scanner is null)
        {
            return;
        }

        var tab = SelectedTab;
        var root = EmptyDirRoot.Trim();
        if (tab == TidyTab.EmptyDirectories && string.IsNullOrWhiteSpace(root))
        {
            StatusText = Loc.Get("Tidy_PickFolderFirst");
            return;
        }

        var seq = Interlocked.Increment(ref _scanSeq);
        IsScanning = true;
        StatusText = Loc.Get("Tidy_Scanning");
        try
        {
            var scanner = _scanner;
            var shortcutRoots = _defaultShortcutRoots;
            var snapshot = await Task.Run(() => tab == TidyTab.EmptyDirectories
                ? scanner.ScanEmptyDirectories(root)
                : scanner.ScanBrokenShortcuts(shortcutRoots));

            if (seq != Volatile.Read(ref _scanSeq))
            {
                return;
            }

            var rows = snapshot.Items.Select(item =>
            {
                var row = new TidyRowItem(item);
                row.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(TidyRowItem.IsSelected))
                    {
                        UpdateSelectedCount();
                    }
                };
                return row;
            }).ToList();

            if (tab == TidyTab.EmptyDirectories)
            {
                _emptyDirRows = rows;
                EmptyDirCount = rows.Count;
            }
            else
            {
                _brokenShortcutRows = rows;
                BrokenShortcutCount = rows.Count;
            }

            StatusText = snapshot.Truncated
                ? Loc.Format("Tidy_ScanTruncated", rows.Count, snapshot.SkippedProtected, snapshot.SkippedLinks)
                : Loc.Format("Tidy_ScanDone", rows.Count, snapshot.SkippedProtected, snapshot.SkippedLinks);
            ApplyFilter();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (seq == Volatile.Read(ref _scanSeq))
            {
                StatusText = e.Message;
            }
        }
        finally
        {
            if (seq == Volatile.Read(ref _scanSeq))
            {
                IsScanning = false;
                RecycleSelectedCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private bool CanRecycleSelected() => CanRecycle;

    [RelayCommand(CanExecute = nameof(CanRecycleSelected))]
    private void RecycleSelected()
    {
        if (_executeRecycle is null)
        {
            return;
        }

        var selected = CurrentList().Where(r => r.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        var kind = SelectedTab == TidyTab.EmptyDirectories ? TidyItemKind.EmptyDirectory : TidyItemKind.BrokenShortcut;
        var targets = new List<TidyRecycleTarget>(selected.Count);
        foreach (var row in selected)
        {
            if (kind == TidyItemKind.EmptyDirectory)
            {
                targets.Add(new TidyRecycleTarget(row.FullPath, kind));
            }
            else if (_fileReader is not null)
            {
                try
                {
                    var facts = _fileReader.Identify(row.FullPath);
                    var modified = new DateTimeOffset(DateTime.SpecifyKind(facts.ModifiedUtc, DateTimeKind.Utc));
                    targets.Add(new TidyRecycleTarget(row.FullPath, kind, facts.Identity, facts.Bytes, modified));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or LinkedPathException)
                {
                }
            }
        }

        if (targets.Count == 0)
        {
            return;
        }

        _overlay.RequestTidyRecycle(kind, targets, _executeRecycle, summary =>
        {
            var recycled = summary.Items
                .Where(i => i.Outcome == RecycleFileOutcome.Recycled)
                .Select(i => i.FullPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (recycled.Count > 0)
            {
                var list = kind == TidyItemKind.EmptyDirectory ? _emptyDirRows : _brokenShortcutRows;
                list.RemoveAll(r => recycled.Contains(r.FullPath));
                EmptyDirCount = _emptyDirRows.Count;
                BrokenShortcutCount = _brokenShortcutRows.Count;
                ApplyFilter();
            }

            StatusText = Loc.Format("Tidy_RecycleDone",
                summary.Items.Count(i => i.Outcome == RecycleFileOutcome.Recycled),
                summary.Items.Count(i => i.Outcome == RecycleFileOutcome.Skipped),
                summary.Items.Count(i => i.Outcome == RecycleFileOutcome.Failed));
        });
    }

    private List<TidyRowItem> CurrentList() =>
        SelectedTab == TidyTab.EmptyDirectories ? _emptyDirRows : _brokenShortcutRows;

    private void ApplyFilter()
    {
        var list = CurrentList();
        var q = SearchText.Trim();
        Items = q.Length == 0
            ? [.. list]
            : list.Where(r =>
                r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.ParentDirectory.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.TargetHint.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        HasScannedCurrentTab = list.Count > 0 || StatusText.Length > 0;
        UpdateSelectedCount();
    }

    private void UpdateSelectedCount()
    {
        SelectedCount = CurrentList().Count(r => r.IsSelected);
        OnPropertyChanged(nameof(CanRecycle));
        RecycleSelectedCommand.NotifyCanExecuteChanged();
    }
}
