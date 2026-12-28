using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Services;

namespace OpenPCManager.App.ViewModels;

public sealed class ServiceRowViewModel(ThirdPartyServiceInfo info)
{
    public ThirdPartyServiceInfo Info { get; } = info;
    public string ServiceName => Info.ServiceName;
    public string DisplayName => string.IsNullOrWhiteSpace(Info.DisplayName) ? Info.ServiceName : Info.DisplayName;
    public string BinaryPath => Info.BinaryPath;
    public string Description => Info.Description ?? "";
    public bool HasDescription => !string.IsNullOrWhiteSpace(Info.Description);
    public bool IsProtected => Info.IsProtected;
    public bool IsDisabled => Info.StartMode == ServiceStartMode.Disabled;
    public bool IsRunning => Info.RunState == ServiceRunState.Running;

    public string StartModeLabel => Info.StartMode switch
    {
        ServiceStartMode.Auto => Loc.Get("Services_StartAuto"),
        ServiceStartMode.Manual => Loc.Get("Services_StartManual"),
        ServiceStartMode.Disabled => Loc.Get("Services_StartDisabled"),
        ServiceStartMode.Boot => Loc.Get("Services_StartBoot"),
        ServiceStartMode.System => Loc.Get("Services_StartSystem"),
        _ => Loc.Get("Services_StartUnknown"),
    };

    public string RunStateLabel => Info.RunState switch
    {
        ServiceRunState.Running => Loc.Get("Services_Running"),
        ServiceRunState.Stopped => Loc.Get("Services_Stopped"),
        ServiceRunState.Paused => Loc.Get("Services_Paused"),
        _ => Loc.Get("Services_StartUnknown"),
    };

    public string StateTone => IsRunning ? "Good" : IsDisabled ? "Neutral" : "Warn";
    public string ProtectionLabel => Info.IsProtected ? Loc.Get("Startup_ProtectedBadge") : Loc.Get("Services_ThirdParty");
    public string ProtectionTone => Info.IsProtected ? "Neutral" : "Brand";
    public bool CanDisable => !Info.IsProtected && !IsDisabled;
    public bool CanRestore => !Info.IsProtected && IsDisabled;
}

/// <summary>
/// ViewModel for third-party Windows services inspection and safe reversible disable/restore.
/// Mutations ALWAYS route through <see cref="OverlayViewModel.RequestHelperAction"/> (ApprovalGate
/// + elevated installed-edition Helper ops 15/16 + %ProgramData% backup). Portable builds are read-only.
/// </summary>
public sealed partial class ServicesViewModel : ObservableObject
{
    private readonly OverlayViewModel? _overlay;
    private readonly IThirdPartyServiceManager? _manager;
    private readonly Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeServiceHelper;
    private readonly bool _isInstalledBuild;
    private readonly Action _backToMore;
    private readonly List<ServiceRowViewModel> _all = [];
    private bool _loaded;
    private int _loadSeq;

    public ServicesViewModel(
        OverlayViewModel? overlay,
        IThirdPartyServiceManager? manager,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeServiceHelper,
        bool isInstalledBuild,
        Action backToMore)
    {
        _overlay = overlay;
        _manager = manager;
        _executeServiceHelper = executeServiceHelper;
        _isInstalledBuild = isInstalledBuild;
        _backToMore = backToMore;
    }

    public bool CanExecuteElevated => _isInstalledBuild && _executeServiceHelper is not null && _overlay is not null;
    public bool ShowPortableHint => !CanExecuteElevated;

    public ObservableCollection<ServiceRowViewModel> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotLoading))]
    public partial bool IsLoading { get; set; }

    public bool IsNotLoading => !IsLoading;

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasStatus { get; set; }

    [ObservableProperty]
    public partial int TotalCount { get; set; }

    [ObservableProperty]
    public partial int RunningCount { get; set; }

    [ObservableProperty]
    public partial int DisabledCount { get; set; }

    [ObservableProperty]
    public partial int ProtectedCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasItems { get; set; }

    public bool IsEmpty => !HasItems && !IsLoading;

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    [RelayCommand]
    private void BackToMore() => _backToMore();

    public async Task EnsureLoadedAsync(CancellationToken cancel = default)
    {
        if (_loaded || IsLoading)
        {
            return;
        }

        await RefreshAsync(cancel);
    }

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken cancel = default)
    {
        if (_manager is null)
        {
            _loaded = true;
            _all.Clear();
            ApplyFilter();
            return;
        }

        var seq = Interlocked.Increment(ref _loadSeq);
        IsLoading = true;
        try
        {
            var list = await Task.Run(() => _manager.ListThirdPartyServices(checkSignatures: true, cancel), cancel);
            if (seq != Volatile.Read(ref _loadSeq))
            {
                return;
            }

            _loaded = true;
            _all.Clear();
            foreach (var item in list.OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                _all.Add(new ServiceRowViewModel(item));
            }

            TotalCount = _all.Count;
            RunningCount = _all.Count(s => s.IsRunning);
            DisabledCount = _all.Count(s => s.IsDisabled);
            ProtectedCount = _all.Count(s => s.IsProtected);
            ApplyFilter();
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer refresh.
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (seq == Volatile.Read(ref _loadSeq))
            {
                StatusText = e.Message;
                HasStatus = true;
            }
        }
        finally
        {
            if (seq == Volatile.Read(ref _loadSeq))
            {
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    [RelayCommand]
    private void DisableService(ServiceRowViewModel? row) => RequestServiceChange(row, isRestore: false);

    [RelayCommand]
    private void RestoreService(ServiceRowViewModel? row) => RequestServiceChange(row, isRestore: true);

    private void RequestServiceChange(ServiceRowViewModel? row, bool isRestore)
    {
        if (row is null || !CanExecuteElevated)
        {
            return;
        }

        if (isRestore ? !row.CanRestore : !row.CanDisable)
        {
            return;
        }

        var request = isRestore
            ? HelperRequest.RestoreThirdPartyService(row.ServiceName)
            : HelperRequest.DisableThirdPartyService(row.ServiceName);
        var summary = Loc.Format(
            isRestore ? "Services_ConfirmRestore" : "Services_ConfirmDisable",
            row.DisplayName);
        var lines = new List<ResultLine>
        {
            new($"{row.DisplayName} ({row.ServiceName})", row.StartModeLabel),
        };

        _overlay!.RequestHelperAction(
            request,
            $"service:{row.ServiceName}",
            summary,
            lines,
            "Services_ConfirmNote",
            _executeServiceHelper!,
            onFinished: () => _ = RefreshAsync(),
            onResult: response =>
            {
                StatusText = response.Status == HelperStatus.Succeeded
                    ? Loc.Format(isRestore ? "Services_RestoredOk" : "Services_DisabledOk", row.DisplayName)
                    : (response.Detail ?? Loc.Get("Services_ActionFailed"));
                HasStatus = true;
            });
    }

    public void ApplyFilter()
    {
        Items.Clear();
        var q = (SearchText ?? "").Trim();
        foreach (var row in _all)
        {
            if (q.Length == 0
                || row.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.ServiceName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.BinaryPath.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                Items.Add(row);
            }
        }

        HasItems = Items.Count > 0;
        OnPropertyChanged(nameof(IsEmpty));
    }
}
