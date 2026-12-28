using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Space;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

public enum SpaceTab { Map, LargeFiles, Duplicates, SimilarImages }

public sealed record ExtensionStatRow(
    string ExtensionLabel,
    string CategoryLabel,
    Tone CategoryTone,
    string CountText,
    string SizeText,
    string ShareText,
    double Share,
    bool IsOtherBucket);

public sealed record SpaceRootOption(string Label, string Path)
{
    public override string ToString() => Label;
}

public sealed record SpaceBreadcrumb(string Label, SpaceNode Node, bool IsCurrent);

public sealed record SpaceChildRow(
    string Name,
    string FullPath,
    string SizeText,
    string ShareText,
    double Share,
    string CountText,
    bool IsDirectory,
    SymbolRegular Icon,
    SpaceNode? Node);

public sealed record SpaceTopFolderRow(
    string Name,
    string RelativePath,
    string FullPath,
    string SizeText,
    string ShareText,
    double Share,
    string CountText,
    SpaceNode Node);

/// <summary>ViewModel for the read-only disk space map (treemap) and top large folders page.</summary>
public sealed partial class SpaceViewModel : ObservableObject
{
    private readonly Action _openCleanup;
    private readonly Func<string?>? _pickFolder;
    private readonly Action<string>? _revealInExplorer;
    private readonly IExtensionStatsAnalyzer _extensionStatsAnalyzer;
    private SpaceSnapshot? _loaded;
    private int _extStatsSeq;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bmp", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif",
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma", ".opus",
    };

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".js", ".ts", ".jsx", ".tsx", ".py", ".json", ".xml", ".yaml", ".yml",
        ".html", ".css", ".cpp", ".c", ".h", ".hpp", ".java", ".go", ".rs", ".sql", ".ps1", ".sh",
    };

    public SpaceViewModel(
        SpaceSession session,
        IReadOnlyList<SpaceRootOption> roots,
        Action openCleanup,
        Func<string?>? pickFolder = null,
        Action<string>? revealInExplorer = null,
        LargeFilesViewModel? largeFiles = null,
        DuplicateFilesViewModel? duplicates = null,
        SimilarImagesViewModel? similarImages = null,
        IExtensionStatsAnalyzer? extensionStatsAnalyzer = null)
    {
        Session = session;
        _openCleanup = openCleanup;
        _pickFolder = pickFolder;
        _revealInExplorer = revealInExplorer;
        LargeFiles = largeFiles;
        Duplicates = duplicates;
        SimilarImages = similarImages;
        _extensionStatsAnalyzer = extensionStatsAnalyzer ?? new ExtensionStatsAnalyzer();

        foreach (var root in roots)
        {
            Roots.Add(root);
        }

        if (!string.IsNullOrEmpty(session.LastRootPath))
        {
            var match = Roots.FirstOrDefault(r => string.Equals(r.Path, session.LastRootPath, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                match = new SpaceRootOption(session.LastRootPath, session.LastRootPath);
                Roots.Add(match);
            }

            SelectedRoot = match;
        }
        else if (Roots.Count > 0)
        {
            SelectedRoot = Roots[0];
        }

        HoveredText = Loc.Get("Space_HoverHint");
        if (session.Snapshot is { } existing)
        {
            ApplySnapshot(existing);
        }
    }

    public SpaceSession Session { get; }

    public LargeFilesViewModel? LargeFiles { get; }

    public DuplicateFilesViewModel? Duplicates { get; }

    public SimilarImagesViewModel? SimilarImages { get; }

    public bool HasLargeFilesTab => LargeFiles is not null;

    public bool HasDuplicatesTab => Duplicates is not null;

    public bool HasSimilarImagesTab => SimilarImages is not null;

    public bool HasExtraTabs => HasLargeFilesTab || HasDuplicatesTab || HasSimilarImagesTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMapTab))]
    [NotifyPropertyChangedFor(nameof(IsLargeFilesTab))]
    [NotifyPropertyChangedFor(nameof(IsDuplicatesTab))]
    [NotifyPropertyChangedFor(nameof(IsSimilarImagesTab))]
    public partial SpaceTab ActiveTab { get; set; } = SpaceTab.Map;

    public bool IsMapTab => ActiveTab == SpaceTab.Map;
    public bool IsLargeFilesTab => ActiveTab == SpaceTab.LargeFiles && LargeFiles is not null;
    public bool IsDuplicatesTab => ActiveTab == SpaceTab.Duplicates && Duplicates is not null;
    public bool IsSimilarImagesTab => ActiveTab == SpaceTab.SimilarImages && SimilarImages is not null;

    public ObservableCollection<SpaceRootOption> Roots { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial SpaceRootOption? SelectedRoot { get; set; }

    partial void OnSelectedRootChanged(SpaceRootOption? value)
    {
        LargeFiles?.Refresh();
        Duplicates?.Refresh();
        SimilarImages?.Refresh();
    }

    [ObservableProperty]
    public partial SpaceNode? CurrentNode { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<SpaceNode> CurrentChildren { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<SpaceChildRow> CurrentRows { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<SpaceTopFolderRow> TopFolders { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExtensionStats))]
    public partial IReadOnlyList<ExtensionStatRow> ExtensionStats { get; private set; } = [];

    [ObservableProperty]
    public partial string ExtensionStatsSummaryText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsComputingExtensionStats { get; private set; }

    public Task ExtensionStatsTask { get; private set; } = Task.CompletedTask;

    public bool HasExtensionStats => ExtensionStats.Count > 0;

    [ObservableProperty]
    public partial IReadOnlyList<SpaceBreadcrumb> Breadcrumbs { get; private set; } = [];

    [ObservableProperty]
    public partial string HoveredText { get; private set; } = "";

    public bool IsIdle => Session.Phase == SpacePhase.Idle;
    public bool IsScanning => Session.Phase == SpacePhase.Scanning;
    public bool IsFailed => Session.Phase == SpacePhase.Failed;
    public bool HasResult => Session.Phase == SpacePhase.Done && Session.Snapshot is { Root.Bytes: > 0 };
    public bool IsEmpty => Session.Phase == SpacePhase.Done && Session.Snapshot is { Root.Bytes: 0 };
    public bool ShowState => !HasResult;
    public bool CanStart => !IsScanning && !(LargeFiles?.IsScanning ?? false) && !(Duplicates?.IsScanning ?? false) && !(SimilarImages?.IsScanning ?? false) && SelectedRoot is not null;
    public bool CanChangeRoot => !IsScanning && !(LargeFiles?.IsScanning ?? false) && !(Duplicates?.IsScanning ?? false) && !(SimilarImages?.IsScanning ?? false);
    public bool CanPickFolder => _pickFolder is not null && CanChangeRoot;
    public bool CanReveal => _revealInExplorer is not null && CurrentNode is not null;
    public bool CanGoUp => Breadcrumbs.Count > 1;
    public bool HasTopFolders => TopFolders.Count > 0;
    public string CurrentPath => CurrentNode?.FullPath ?? "";

    public string Title => Loc.Get(Session.Phase switch
    {
        SpacePhase.Scanning => "Space_RunningTitle",
        SpacePhase.Failed => "Space_FailedTitle",
        SpacePhase.Done => "Space_EmptyTitle",
        _ => "Space_IdleTitle",
    });

    public string Message => Session.Phase switch
    {
        SpacePhase.Scanning => ProgressText,
        SpacePhase.Failed => Loc.Get("Space_FailedMessage"),
        SpacePhase.Done => WarningText.Length > 0 ? WarningText : Loc.Get("Space_EmptyMessage"),
        _ => Loc.Get("Space_IdleMessage"),
    };

    public string StartText => Loc.Get(IsIdle ? "Space_Start" : "Space_Again");

    public string ProgressText => Loc.Format(
        "Space_Progress",
        Session.Progress.FoldersScanned,
        Session.Progress.FilesScanned,
        Text.Size(Session.Progress.TotalBytes));

    public string WarningText => Session.Snapshot?.Status switch
    {
        SpaceScanStatus.Cancelled => Loc.Get("Space_CancelledWarning"),
        SpaceScanStatus.Partial => Loc.Get("Space_PartialWarning"),
        _ => "",
    };

    public bool HasWarning => WarningText.Length > 0;

    public string TotalSizeText => Session.Snapshot is { } snap ? Text.Size(snap.Root.Bytes) : "";

    public string SummaryMetaText => Session.Snapshot is { } snap
        ? Loc.Format("Space_SummaryMeta", snap.Root.FolderCount, snap.Root.FileCount)
        : "";

    public string SkippedSummaryText
    {
        get
        {
            if (Session.Snapshot is not { } snap)
            {
                return "";
            }

            var parts = new List<string>(3);
            if (snap.SkippedLinks > 0) parts.Add(Loc.Format("Space_SkippedLinks", snap.SkippedLinks));
            if (snap.SkippedCloudOnly > 0) parts.Add(Loc.Format("Space_SkippedCloud", snap.SkippedCloudOnly));
            if (snap.SkippedInaccessible > 0) parts.Add(Loc.Format("Space_SkippedDenied", snap.SkippedInaccessible));
            return string.Join(" · ", parts);
        }
    }

    public bool HasSkippedSummary => SkippedSummaryText.Length > 0;

    public string HardLinkSummaryText => Session.Snapshot is { HardLinkDuplicates: > 0 } snap
        ? Loc.Format("Space_HardLinksDedup", snap.HardLinkDuplicates, Text.Size(snap.HardLinkSavedBytes))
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
        OnPropertyChanged(nameof(CanChangeRoot));
        OnPropertyChanged(nameof(CanPickFolder));
        OnPropertyChanged(nameof(CanReveal));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(StartText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(WarningText));
        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(TotalSizeText));
        OnPropertyChanged(nameof(SummaryMetaText));
        OnPropertyChanged(nameof(SkippedSummaryText));
        OnPropertyChanged(nameof(HasSkippedSummary));
        OnPropertyChanged(nameof(HardLinkSummaryText));
        OnPropertyChanged(nameof(HasHardLinkSummary));
        OnPropertyChanged(nameof(CurrentPath));
        OnPropertyChanged(nameof(HasTopFolders));

        StartCommand.NotifyCanExecuteChanged();
        PickFolderCommand.NotifyCanExecuteChanged();
        GoUpCommand.NotifyCanExecuteChanged();
        RevealCommand.NotifyCanExecuteChanged();
    }

    private void ApplySnapshot(SpaceSnapshot snap)
    {
        _loaded = snap;
        var rootBytes = snap.Root.Bytes;
        TopFolders = snap.TopFolders
            .Select(f => new SpaceTopFolderRow(
                f.Name,
                RelativeDisplay(snap.RootPath, f.FullPath),
                f.FullPath,
                Text.Size(f.Bytes),
                $"{f.Share * 100:0.#}%",
                rootBytes > 0 ? Math.Clamp(f.Share, 0, 1) : 0,
                Loc.Format("Space_FilesCount", f.FileCount),
                f.Node))
            .ToList();

        NavigateToChain([snap.Root]);
        ExtensionStatsTask = ComputeExtensionStatsAsync(snap);
    }

    private async Task ComputeExtensionStatsAsync(SpaceSnapshot snap)
    {
        var seq = Interlocked.Increment(ref _extStatsSeq);
        IsComputingExtensionStats = true;
        try
        {
            var summary = await Task.Run(() => _extensionStatsAnalyzer.Analyze(snap, ExtensionStatsAnalyzer.DefaultTopN, includeOtherBucket: true));
            if (seq != Volatile.Read(ref _extStatsSeq))
            {
                return;
            }

            ExtensionStats = summary.Items
                .Select(item =>
                {
                    var isOther = string.Equals(item.Extension, ExtensionStatsSummary.OtherLabel, StringComparison.Ordinal);
                    var isNoExt = string.Equals(item.Extension, ExtensionStatsSummary.NoExtensionLabel, StringComparison.Ordinal);
                    var extLabel = isOther
                        ? Loc.Get("Space_OtherShort")
                        : isNoExt
                            ? Loc.Get("Space_ExtNoExtension")
                            : item.Extension;
                    var (catLabel, catTone) = ClassifyExtensionCategory(item.Extension, isOther, isNoExt);
                    return new ExtensionStatRow(
                        extLabel,
                        catLabel,
                        catTone,
                        Loc.Format("Space_FilesCount", item.FileCount),
                        Text.Size(item.Bytes),
                        $"{item.Share * 100:0.#}%",
                        Math.Clamp(item.Share, 0d, 1d),
                        isOther);
                })
                .ToList();
            ExtensionStatsSummaryText = Loc.Format("Space_ExtSummary", summary.DistinctExtensionCount, summary.TotalFileCount);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (seq == Volatile.Read(ref _extStatsSeq))
            {
                ExtensionStats = [];
                ExtensionStatsSummaryText = "";
            }
        }
        finally
        {
            if (seq == Volatile.Read(ref _extStatsSeq))
            {
                IsComputingExtensionStats = false;
            }
        }
    }

    private static (string Label, Tone Tone) ClassifyExtensionCategory(string extension, bool isOther, bool isNoExt)
    {
        if (isOther || isNoExt)
        {
            return (Loc.Get("LargeFileCategory_Other"), Tone.Neutral);
        }

        if (ImageExtensions.Contains(extension))
        {
            return (Loc.Get("Space_ExtCategoryImage"), Tone.Good);
        }

        if (AudioExtensions.Contains(extension))
        {
            return (Loc.Get("Space_ExtCategoryAudio"), Tone.Brand);
        }

        if (CodeExtensions.Contains(extension))
        {
            return (Loc.Get("Space_ExtCategoryCode"), Tone.Neutral);
        }

        var category = UserFileSafetyPolicy.ClassifyCategory("file" + extension);
        return category switch
        {
            LargeFileCategory.Video => (Loc.Get("LargeFileCategory_Video"), Tone.Brand),
            LargeFileCategory.Archive => (Loc.Get("LargeFileCategory_Archive"), Tone.Warn),
            LargeFileCategory.InstallerImage => (Loc.Get("LargeFileCategory_InstallerImage"), Tone.Warn),
            LargeFileCategory.Document => (Loc.Get("LargeFileCategory_Document"), Tone.Good),
            _ => (Loc.Get("LargeFileCategory_Other"), Tone.Neutral),
        };
    }

    private void NavigateToChain(IReadOnlyList<SpaceNode> chain)
    {
        if (chain.Count == 0)
        {
            return;
        }

        var target = chain[^1];
        CurrentNode = target;
        Breadcrumbs = chain
            .Select((node, idx) => new SpaceBreadcrumb(node.Name, node, idx == chain.Count - 1))
            .ToList();

        CurrentChildren = target.Children;
        var parentBytes = target.Bytes;
        CurrentRows = target.Children
            .Select(n =>
            {
                var share = parentBytes > 0 ? Math.Clamp((double)n.Bytes / parentBytes, 0, 1) : 0;
                var name = n.IsAggregateFiles ? Loc.Format("Space_OtherFiles", n.FileCount) : n.Name;
                return new SpaceChildRow(
                    name,
                    n.FullPath,
                    Text.Size(n.Bytes),
                    $"{share * 100:0.#}%",
                    share,
                    n.IsDirectory || n.IsAggregateFiles ? Loc.Format("Space_FilesCount", n.FileCount) : "",
                    n.IsDirectory,
                    n.IsDirectory ? SymbolRegular.Folder20 : SymbolRegular.Document20,
                    n.IsDirectory ? n : null);
            })
            .ToList();

        HoveredText = Loc.Get("Space_HoverHint");
        OnPropertyChanged(nameof(CurrentPath));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(CanReveal));
        GoUpCommand.NotifyCanExecuteChanged();
        RevealCommand.NotifyCanExecuteChanged();
    }

    private static string RelativeDisplay(string rootPath, string fullPath)
    {
        try
        {
            var rel = Path.GetRelativePath(rootPath, fullPath);
            return rel == "." ? fullPath : rel;
        }
        catch (ArgumentException)
        {
            return fullPath;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task Start() => SelectedRoot is { } root ? Session.StartAsync(root.Path) : Task.CompletedTask;

    [RelayCommand]
    private void Cancel() => Session.Cancel();

    [RelayCommand(CanExecute = nameof(CanPickFolder))]
    private async Task PickFolder()
    {
        if (_pickFolder is null)
        {
            return;
        }

        var chosen = _pickFolder();
        if (string.IsNullOrWhiteSpace(chosen))
        {
            return;
        }

        var existing = Roots.FirstOrDefault(r => string.Equals(r.Path, chosen, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            existing = new SpaceRootOption(chosen, chosen);
            Roots.Add(existing);
        }

        SelectedRoot = existing;
        if (ActiveTab == SpaceTab.LargeFiles && LargeFiles is not null)
        {
            await LargeFiles.StartAt(existing.Path);
        }
        else if (ActiveTab == SpaceTab.Duplicates && Duplicates is not null)
        {
            await Duplicates.StartAt(existing.Path);
        }
        else if (ActiveTab == SpaceTab.SimilarImages && SimilarImages is not null)
        {
            await SimilarImages.StartAt(existing.Path);
        }
        else
        {
            await Session.StartAsync(existing.Path);
        }
    }

    [RelayCommand]
    private void SelectTab(SpaceTab tab)
    {
        if (tab == SpaceTab.LargeFiles && LargeFiles is null)
        {
            return;
        }

        if (tab == SpaceTab.Duplicates && Duplicates is null)
        {
            return;
        }

        if (tab == SpaceTab.SimilarImages && SimilarImages is null)
        {
            return;
        }

        ActiveTab = tab;
        if (tab == SpaceTab.LargeFiles)
        {
            LargeFiles?.Refresh();
        }
        else if (tab == SpaceTab.Duplicates)
        {
            Duplicates?.Refresh();
        }
        else if (tab == SpaceTab.SimilarImages)
        {
            SimilarImages?.Refresh();
        }
        else
        {
            Refresh();
        }
    }

    [RelayCommand]
    private void DrillDown(SpaceNode? node)
    {
        if (node is not { IsDirectory: true })
        {
            return;
        }

        if (Breadcrumbs.Any(b => ReferenceEquals(b.Node, node)))
        {
            return;
        }

        var chain = Breadcrumbs.Select(b => b.Node).Append(node).ToList();
        NavigateToChain(chain);
    }

    [RelayCommand]
    private void NavigateBreadcrumb(SpaceBreadcrumb? crumb)
    {
        if (crumb is null || crumb.IsCurrent)
        {
            return;
        }

        var idx = -1;
        for (var i = 0; i < Breadcrumbs.Count; i++)
        {
            if (ReferenceEquals(Breadcrumbs[i], crumb))
            {
                idx = i;
                break;
            }
        }

        if (idx >= 0)
        {
            NavigateToChain(Breadcrumbs.Take(idx + 1).Select(b => b.Node).ToList());
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private void GoUp()
    {
        if (Breadcrumbs.Count > 1)
        {
            NavigateToChain(Breadcrumbs.Take(Breadcrumbs.Count - 1).Select(b => b.Node).ToList());
        }
    }

    [RelayCommand]
    private void JumpToFolder(SpaceTopFolderRow? row)
    {
        if (row is null || Session.Snapshot is not { } snap)
        {
            return;
        }

        var chain = SpaceScanner.FindPath(snap.Root, row.FullPath);
        if (chain is { Count: > 0 })
        {
            NavigateToChain(chain);
        }
    }

    [RelayCommand]
    private void Hover(TreemapRect? rect)
    {
        if (rect is null)
        {
            HoveredText = Loc.Get("Space_HoverHint");
            return;
        }

        var label = rect.Node is { IsAggregateFiles: true } agg
            ? Loc.Format("Space_OtherFiles", agg.FileCount)
            : rect.IsAggregate
                ? Loc.Get("Space_OtherShort")
                : rect.Label;
        var share = $"{rect.Share * 100:0.#}%";
        var count = rect.Node?.FileCount ?? 0;
        HoveredText = Loc.Format("Space_HoverItem", label, Text.Size(rect.Bytes), share, count);
    }

    [RelayCommand(CanExecute = nameof(CanReveal))]
    private void Reveal()
    {
        if (CurrentNode is { } node)
        {
            _revealInExplorer?.Invoke(node.FullPath);
        }
    }

    [RelayCommand]
    private void OpenCleanup() => _openCleanup();
}
