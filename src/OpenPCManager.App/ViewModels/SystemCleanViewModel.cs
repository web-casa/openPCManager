using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.SystemClean;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

public sealed partial class SystemCacheCard : ObservableObject
{
    public SystemCacheCard(
        SystemCacheTargetId id,
        SymbolRegular icon,
        string title,
        string description,
        string safeNote,
        string pathHint,
        string sizeText,
        string filesText,
        Tone statusTone,
        string statusText,
        bool canClean,
        string cleanButtonText)
    {
        Id = id;
        Icon = icon;
        Title = title;
        Description = description;
        SafeNote = safeNote;
        PathHint = pathHint;
        SizeText = sizeText;
        FilesText = filesText;
        StatusTone = statusTone;
        StatusText = statusText;
        CanClean = canClean;
        CleanButtonText = cleanButtonText;
    }

    public SystemCacheTargetId Id { get; }
    public SymbolRegular Icon { get; }
    public string Title { get; }
    public string Description { get; }
    public string SafeNote { get; }
    public string PathHint { get; }
    public string SizeText { get; }
    public string FilesText { get; }
    public Tone StatusTone { get; }
    public string StatusText { get; }
    public bool CanClean { get; }
    public string CleanButtonText { get; }
    public bool HasFiles => FilesText.Length > 0;
}

/// <summary>
/// ViewModel for curated Windows system cache cleanup (Windows Update download cache,
/// Delivery Optimization cache, and DISM StartComponentCleanup). Read-only estimation runs
/// as standard user; cleaning executes strictly via the installed-edition Helper behind ApprovalGate.
/// </summary>
public sealed partial class SystemCleanViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly ISystemCacheReader? _reader;
    private readonly Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeClean;
    private readonly bool _isInstalledBuild;
    private readonly Action _backToHub;
    private readonly IExtendedSystemEstimator? _extendedEstimator;
    private SystemCacheSnapshot? _snapshot;
    private int _loadSeq;

    public SystemCleanViewModel(
        OverlayViewModel overlay,
        ISystemCacheReader? reader = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeClean = null,
        bool isInstalledBuild = false,
        Action? backToHub = null,
        IExtendedSystemEstimator? extendedEstimator = null)
    {
        _overlay = overlay;
        _reader = reader;
        _executeClean = executeClean;
        _isInstalledBuild = isInstalledBuild;
        _backToHub = backToHub ?? (() => { });
        _extendedEstimator = extendedEstimator;
    }

    public bool IsSupported => _reader is not null;
    public bool CanExecuteElevated => _isInstalledBuild && _executeClean is not null;
    public bool ShowPortableHint => !CanExecuteElevated;

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    public partial string HeroTitle { get; private set; } = "";

    [ObservableProperty]
    public partial string HeroSubtitle { get; private set; } = "";

    [ObservableProperty]
    public partial string ModeBadgeText { get; private set; } = "";

    [ObservableProperty]
    public partial Tone ModeBadgeTone { get; private set; } = Tone.Brand;

    [ObservableProperty]
    public partial string TotalEstimatedText { get; private set; } = "—";

    [ObservableProperty]
    public partial string TotalFilesText { get; private set; } = "—";

    [ObservableProperty]
    public partial string LastStatusText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasLastStatus { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<SystemCacheCard> Items { get; private set; } = [];

    [ObservableProperty]
    public partial bool HasExtendedEstimate { get; private set; }

    [ObservableProperty]
    public partial string WindowsOldText { get; private set; } = "—";

    [ObservableProperty]
    public partial string RecycleBinText { get; private set; } = "—";

    [ObservableProperty]
    public partial string DriverStoreText { get; private set; } = "—";

    [RelayCommand]
    private void BackToHub() => _backToHub();

    public void EnsureLoaded()
    {
        if (_snapshot is null)
        {
            Refresh();
        }
    }

    public Task EnsureLoadedAsync() =>
        IsLoading || _snapshot is not null ? Task.CompletedTask : RefreshAsync();

    public void Refresh()
    {
        if (_reader is null)
        {
            return;
        }

        _ = Interlocked.Increment(ref _loadSeq);
        var snap = _reader.ReadEstimate(CanExecuteElevated);
        _snapshot = snap;
        ApplySnapshot(snap);
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_reader is null)
        {
            return;
        }

        var seq = Interlocked.Increment(ref _loadSeq);
        IsLoading = true;
        try
        {
            var reader = _reader;
            var canExec = CanExecuteElevated;
            var snap = await Task.Run(() => reader.ReadEstimate(canExec));
            if (seq == Volatile.Read(ref _loadSeq))
            {
                _snapshot = snap;
                ApplySnapshot(snap);
            }

            if (_extendedEstimator is { } est)
            {
                var ext = await est.ReadEstimateAsync();
                if (seq == Volatile.Read(ref _loadSeq))
                {
                    WindowsOldText = ext.WindowsOld.Exists
                        ? Text.Size(ext.WindowsOld.EstimatedBytes) + (ext.WindowsOld.Truncated ? "+" : "")
                        : Loc.Get("SystemClean_ExtNotFound");
                    var rbBytes = ext.RecycleBins.Where(b => b.Available).Sum(b => Math.Max(0, b.SizeBytes));
                    var rbItems = ext.RecycleBins.Where(b => b.Available).Sum(b => Math.Max(0, b.ItemCount));
                    RecycleBinText = $"{Text.Size(rbBytes)} ({rbItems})";
                    DriverStoreText = ext.DriverStore.Succeeded
                        ? Loc.Format("SystemClean_ExtDriverCount", ext.DriverStore.Packages.Count)
                        : Loc.Get("SystemClean_SizeUnknown");
                    HasExtendedEstimate = true;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (seq == Volatile.Read(ref _loadSeq))
            {
                LastStatusText = Loc.Format("SystemClean_Failed", e.Message);
                HasLastStatus = true;
            }
        }
        finally
        {
            if (seq == Volatile.Read(ref _loadSeq))
            {
                IsLoading = false;
            }
        }
    }

    [RelayCommand]
    private void CleanItem(SystemCacheCard? card)
    {
        if (card is null || !CanExecuteElevated || _executeClean is null)
        {
            return;
        }

        var request = HelperRequest.CleanSystemCache(card.Id);
        var summary = Loc.Format("SystemClean_ConfirmSummary", card.Title);
        _overlay.RequestHelperAction(
            request,
            $"system-clean-{card.Id}",
            summary,
            [new ResultLine(card.Title, card.SizeText)],
            card.Id == SystemCacheTargetId.ComponentStoreCleanup
                ? "SystemClean_ConfirmDismNote"
                : "SystemClean_ConfirmCacheNote",
            _executeClean,
            onResult: OnCleanResult);
    }

    private void OnCleanResult(HelperResponse response)
    {
        var r = response.SystemCacheResult;
        if (response.Status == HelperStatus.Succeeded && r is not null)
        {
            LastStatusText = r.Target == SystemCacheTargetId.ComponentStoreCleanup
                ? Loc.Get(r.Detail == "RebootRequired" ? "SystemClean_DoneReboot" : "SystemClean_DoneDism")
                : Loc.Format("SystemClean_DoneCache", Text.Size(r.FreedBytes), r.RemovedFiles, r.SkippedFiles);
            HasLastStatus = true;
        }
        else if (response.Status != HelperStatus.Cancelled)
        {
            LastStatusText = Loc.Format("SystemClean_Failed", response.Detail ?? Loc.Get("HelperStatus_" + response.Status));
            HasLastStatus = true;
        }

        _ = RefreshAsync();
    }

    private void ApplySnapshot(SystemCacheSnapshot snapshot)
    {
        var knownBytes = snapshot.Items.Where(i => !i.SizeUnknown).Sum(i => Math.Max(0, i.EstimatedBytes));
        var knownFiles = snapshot.Items.Where(i => !i.SizeUnknown).Sum(i => Math.Max(0, i.EstimatedFiles));

        TotalEstimatedText = Text.Size(knownBytes);
        TotalFilesText = Loc.Format("SystemClean_FilesCount", knownFiles);
        HeroTitle = knownBytes > 0
            ? Loc.Format("SystemClean_HeroFound", Text.Size(knownBytes))
            : Loc.Get("SystemClean_HeroClean");
        HeroSubtitle = Loc.Get(CanExecuteElevated ? "SystemClean_HeroSubInstalled" : "SystemClean_HeroSubPortable");
        ModeBadgeText = Loc.Get(CanExecuteElevated ? "SystemClean_ModeInstalled" : "SystemClean_ModeReadOnly");
        ModeBadgeTone = CanExecuteElevated ? Tone.Good : Tone.Brand;

        Items = snapshot.Items.Select(MapCard).ToList();
    }

    private SystemCacheCard MapCard(SystemCacheItem item)
    {
        var (icon, titleKey, descKey, safeKey) = item.Id switch
        {
            SystemCacheTargetId.WindowsUpdateDownload => (
                SymbolRegular.ArrowDownload24,
                "SystemClean_WuTitle",
                "SystemClean_WuDesc",
                "SystemClean_WuSafe"),
            SystemCacheTargetId.DeliveryOptimization => (
                SymbolRegular.Globe24,
                "SystemClean_DoTitle",
                "SystemClean_DoDesc",
                "SystemClean_DoSafe"),
            _ => (
                SymbolRegular.Storage24,
                "SystemClean_DismTitle",
                "SystemClean_DismDesc",
                "SystemClean_DismSafe"),
        };

        var sizeText = item.SizeUnknown ? Loc.Get("SystemClean_SizeUnknown") : Text.Size(item.EstimatedBytes);
        var filesText = item.SizeUnknown ? "" : Loc.Format("SystemClean_FilesCount", item.EstimatedFiles);
        var statusTone = CanExecuteElevated ? Tone.Good : Tone.Neutral;
        var statusText = Loc.Get(CanExecuteElevated ? "SystemClean_RequiresUac" : "SystemClean_InstalledOnly");
        var btnText = Loc.Get(CanExecuteElevated ? "SystemClean_ActionClean" : "SystemClean_InstalledOnly");

        return new SystemCacheCard(
            item.Id,
            icon,
            Loc.Get(titleKey),
            Loc.Get(descKey),
            Loc.Get(safeKey),
            item.PathHint,
            sizeText,
            filesText,
            statusTone,
            statusText,
            CanExecuteElevated,
            btnText);
    }
}
