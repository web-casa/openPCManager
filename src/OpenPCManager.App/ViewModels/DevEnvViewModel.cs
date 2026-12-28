using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core.Diagnostics;

namespace OpenPCManager.App.ViewModels;

public enum DevEnvTab { Runtimes, VirtualDisks, Caches }

public sealed record DevRuntimeRow(string Name, string VersionText, string PathText, Tone StatusTone, string StatusLabel);

public sealed record DevVirtualDiskRow(string Source, string Name, string Path, string SizeText, string ReclaimCommand);

public sealed record DevCacheRow(string DisplayName, string Path, string SizeText, string FilesText, bool Exists, double Share);

/// <summary>ViewModel for Developer Environment, WSL/Docker VHDX, and rebuildable cache diagnostics.</summary>
public sealed partial class DevEnvViewModel : ObservableObject
{
    private readonly IDevEnvInspector? _inspector;
    private readonly Action<string>? _revealFolder;
    private readonly Action<string>? _copyText;
    private readonly Action _openCleanup;
    private DevEnvSnapshot? _lastSnapshot;
    private CancellationTokenSource? _cts;

    public DevEnvViewModel(
        IDevEnvInspector? inspector,
        Action<string>? revealFolder,
        Action<string>? copyText,
        Action openCleanup)
    {
        _inspector = inspector;
        _revealFolder = revealFolder;
        _copyText = copyText;
        _openCleanup = openCleanup;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRuntimesTab))]
    [NotifyPropertyChangedFor(nameof(IsVirtualDisksTab))]
    [NotifyPropertyChangedFor(nameof(IsCachesTab))]
    public partial DevEnvTab ActiveTab { get; set; } = DevEnvTab.Runtimes;

    public bool IsRuntimesTab => ActiveTab == DevEnvTab.Runtimes;
    public bool IsVirtualDisksTab => ActiveTab == DevEnvTab.VirtualDisks;
    public bool IsCachesTab => ActiveTab == DevEnvTab.Caches;

    public ObservableCollection<DevRuntimeRow> Runtimes { get; } = [];
    public ObservableCollection<DevVirtualDiskRow> VirtualDisks { get; } = [];
    public ObservableCollection<DevCacheRow> Caches { get; } = [];

    public bool HasVirtualDisks => VirtualDisks.Count > 0;
    public bool HasCaches => Caches.Count > 0;
    public bool CanInspect => _inspector is not null && !IsScanning;
    public bool CanReveal => _revealFolder is not null;
    public bool CanCopy => _copyText is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInspect))]
    public partial bool IsScanning { get; private set; }

    [ObservableProperty]
    public partial bool HasScanned { get; private set; }

    [ObservableProperty]
    public partial string InstalledCountText { get; private set; } = "—";

    [ObservableProperty]
    public partial string VirtualDiskTotalText { get; private set; } = "—";

    [ObservableProperty]
    public partial string CacheTotalText { get; private set; } = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeedback))]
    public partial string FeedbackText { get; private set; } = "";

    public bool HasFeedback => FeedbackText.Length > 0;

    public Task EnsureLoadedAsync() => HasScanned || IsScanning ? Task.CompletedTask : RefreshAsync();

    [RelayCommand]
    private void SelectTab(DevEnvTab tab) => ActiveTab = tab;

    [RelayCommand(CanExecute = nameof(CanInspect))]
    public async Task RefreshAsync()
    {
        if (_inspector is null || IsScanning)
        {
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        IsScanning = true;
        FeedbackText = "";
        RefreshCommand.NotifyCanExecuteChanged();
        try
        {
            var snap = await _inspector.InspectAsync(_cts.Token);
            ApplySnapshot(snap);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            FeedbackText = Loc.Get("DevEnv_ScanFailed");
        }
        finally
        {
            IsScanning = false;
            RefreshCommand.NotifyCanExecuteChanged();
        }
    }

    public void CancelScan() => _cts?.Cancel();

    private void ApplySnapshot(DevEnvSnapshot snap)
    {
        _lastSnapshot = snap;
        Runtimes.Clear();
        foreach (var r in snap.Runtimes)
        {
            Runtimes.Add(new DevRuntimeRow(
                r.Name,
                r.IsInstalled ? (r.Version ?? Loc.Get("DevEnv_Installed")) : "—",
                r.Path ?? "",
                r.IsInstalled ? Tone.Good : Tone.Neutral,
                Loc.Get(r.IsInstalled ? "DevEnv_Installed" : "DevEnv_NotFound")));
        }

        VirtualDisks.Clear();
        foreach (var v in snap.VirtualDisks)
        {
            VirtualDisks.Add(new DevVirtualDiskRow(v.Source, v.Name, v.Path, Text.Size(v.Bytes), v.SuggestedReclaimCommand));
        }

        Caches.Clear();
        var maxBytes = snap.Caches.Where(c => c.Exists).Select(c => c.Bytes).DefaultIfEmpty(1L).Max();
        foreach (var c in snap.Caches)
        {
            Caches.Add(new DevCacheRow(
                c.DisplayName,
                c.Path,
                c.Exists ? Text.Size(c.Bytes) : Loc.Get("DevEnv_NotFound"),
                c.Exists ? Loc.Format("Space_FilesCount", c.FileCount) : "",
                c.Exists,
                c.Exists && maxBytes > 0 ? Math.Clamp((double)c.Bytes / maxBytes, 0, 1) : 0));
        }

        InstalledCountText = $"{snap.Runtimes.Count(r => r.IsInstalled)} / {snap.Runtimes.Count}";
        VirtualDiskTotalText = Text.Size(snap.TotalVirtualDiskBytes);
        CacheTotalText = Text.Size(snap.TotalCacheBytes);
        HasScanned = true;
        OnPropertyChanged(nameof(HasVirtualDisks));
        OnPropertyChanged(nameof(HasCaches));
    }

    [RelayCommand]
    private void CopySummary()
    {
        if (_lastSnapshot is null || _copyText is null)
        {
            return;
        }

        _copyText(DevEnvReportFormatter.FormatSummary(_lastSnapshot));
        FeedbackText = Loc.Get("DevEnv_Copied");
    }

    [RelayCommand]
    private void CopyText(string? text)
    {
        if (!string.IsNullOrWhiteSpace(text) && _copyText is not null)
        {
            _copyText(text);
            FeedbackText = Loc.Format("DevEnv_CopiedCmd", text);
        }
    }

    [RelayCommand]
    private void RevealFolder(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            _revealFolder?.Invoke(path);
        }
    }

    [RelayCommand]
    private void OpenCleanup() => _openCleanup();
}
