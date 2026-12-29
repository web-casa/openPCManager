using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core.Diagnostics;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.App.ViewModels;

/// <summary>
/// UI-layer WinGet command dispatched to the host (Phase 2 maps this to
/// OverlayViewModel.RequestWinGetAction) without coupling directly to S2's new types.
/// </summary>
public sealed record RuntimeWinGetCommand(
    bool IsUpgrade,
    string PackageId,
    string DisplayName);

public sealed record RuntimeCatalogRow(
    string Id,
    string DisplayName,
    string? WingetPackageId,
    string? OfficialDownloadUrl,
    string Guidance,
    bool IsPrivateAppDll,
    string? WingetInstallCommand,
    bool IsHighlighted,
    bool HasWingetId,
    bool HasOfficialUrl)
{
    public override string ToString() => $"{DisplayName} ({Id})";
}

public sealed record WinGetUpgradeRow(
    string Name,
    string Id,
    string InstalledVersion,
    string AvailableVersion,
    string Source,
    string? WingetUpgradeCommand,
    bool IsValidPackageId,
    bool IsRunning = false)
{
    public override string ToString() => $"{Name} {InstalledVersion} -> {AvailableVersion}";
}

/// <summary>
/// ViewModel combining WinGet Software Updates (strictly offline-by-default until user clicks Check)
/// and the official Microsoft Runtime catalog for 1-click handoff from Toolbox DLL analysis.
/// Never executes <c>winget</c> directly and never embeds silent agreement flags.
/// </summary>
public sealed partial class RuntimeCatalogViewModel : ObservableObject
{
    private static readonly HashSet<string> AllowedOfficialUrls =
        RuntimeDependencyCatalog.GetAllKnownRuntimes()
            .Select(r => r.OfficialDownloadUrl)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Cast<string>()
            .ToHashSet(StringComparer.Ordinal);

    private readonly Action<RuntimeWinGetCommand, Action>? _requestWinGetAction;
    private readonly IWinGetService? _winGetService;
    private readonly Action<string>? _copyText;
    private readonly Action<string>? _openOfficialUrl;
    private readonly WinGetIgnoreStore? _ignoreStore;
    private readonly Func<string, string, bool>? _isAppRunning;
    private readonly List<RuntimeCatalogRow> _allRuntimes = [];
    private List<WinGetUpgradeItem> _lastFetchedUpgrades = [];

    public RuntimeCatalogViewModel(
        Action<RuntimeWinGetCommand, Action>? requestWinGetAction = null,
        IWinGetService? winGetService = null,
        Action<string>? copyText = null,
        Action<string>? openOfficialUrl = null,
        WinGetIgnoreStore? ignoreStore = null,
        Func<string, string, bool>? isAppRunning = null)
    {
        _requestWinGetAction = requestWinGetAction;
        _winGetService = winGetService;
        _copyText = copyText;
        _openOfficialUrl = openOfficialUrl;
        _ignoreStore = ignoreStore;
        _isAppRunning = isAppRunning;

        foreach (var rec in RuntimeDependencyCatalog.GetAllKnownRuntimes())
        {
            var installCmd = BuildSafeWingetCommand(isUpgrade: false, rec.WingetPackageId);
            var hasUrl = IsAllowedOfficialUrl(rec.OfficialDownloadUrl);
            _allRuntimes.Add(new RuntimeCatalogRow(
                rec.Id,
                UiLabels.RuntimeDisplayName(rec),
                rec.WingetPackageId,
                rec.OfficialDownloadUrl,
                UiLabels.RuntimeGuidance(rec),
                rec.IsPrivateAppDll,
                installCmd,
                IsHighlighted: false,
                HasWingetId: installCmd is not null,
                HasOfficialUrl: hasUrl));
        }

        RebuildRuntimeRows();
    }

    public bool CanRequestWinGetAction => _requestWinGetAction is not null;
    public bool CanCheckUpgrades => _winGetService is not null && !IsCheckingUpgrades;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckUpgradesCommand))]
    public partial bool IsCheckingUpgrades { get; private set; }

    [ObservableProperty]
    public partial bool HasCheckedUpgrades { get; private set; }

    [ObservableProperty]
    public partial string UpgradesStatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    partial void OnSearchTextChanged(string value) => RebuildRuntimeRows();

    [ObservableProperty]
    public partial string? HighlightedRuntimeId { get; private set; }

    [ObservableProperty]
    public partial RuntimeCatalogRow? SelectedRuntime { get; set; }

    public ObservableCollection<RuntimeCatalogRow> Runtimes { get; } = [];
    public ObservableCollection<WinGetUpgradeRow> Upgrades { get; } = [];

    public bool HasUpgrades => Upgrades.Count > 0;
    public bool HasRuntimes => Runtimes.Count > 0;
    public bool HasUpgradesStatus => !string.IsNullOrWhiteSpace(UpgradesStatusText);
    public bool HasStatusText => !string.IsNullOrWhiteSpace(StatusText);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIgnoredUpgrades))]
    [NotifyPropertyChangedFor(nameof(ClearIgnoredText))]
    public partial int IgnoredCount { get; private set; }

    public bool HasIgnoredUpgrades => IgnoredCount > 0;
    public string ClearIgnoredText => Loc.Format("Uninstall_ClearIgnored", IgnoredCount);

    partial void OnUpgradesStatusTextChanged(string value) => OnPropertyChanged(nameof(HasUpgradesStatus));
    partial void OnStatusTextChanged(string value) => OnPropertyChanged(nameof(HasStatusText));

    /// <summary>
    /// Selects and highlights the matching official Microsoft runtime entry (e.g. from Toolbox DLL analysis).
    /// </summary>
    public void HighlightRuntimeId(string? runtimeId)
    {
        if (string.IsNullOrWhiteSpace(runtimeId))
        {
            HighlightedRuntimeId = null;
            SelectedRuntime = null;
            RebuildRuntimeRows();
            return;
        }

        var trimmed = runtimeId.Trim();
        var match = _allRuntimes.FirstOrDefault(r => string.Equals(r.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        HighlightedRuntimeId = match?.Id;
        RebuildRuntimeRows();
        SelectedRuntime = Runtimes.FirstOrDefault(r => r.IsHighlighted);
    }

    /// <summary>
    /// Builds a copy-safe manual winget command without silent agreement flags.
    /// Returns <c>null</c> if <paramref name="packageId"/> fails strict validation.
    /// </summary>
    public static string? BuildSafeWingetCommand(bool isUpgrade, string? packageId)
    {
        if (!WinGetPolicy.IsValidPackageId(packageId))
        {
            return null;
        }

        var verb = isUpgrade ? "upgrade" : "install";
        return $"winget {verb} --id {packageId} -e";
    }

    /// <summary>
    /// Returns true only for absolute HTTPS URLs matching an official Microsoft entry in
    /// <see cref="RuntimeDependencyCatalog"/>.
    /// </summary>
    public static bool IsAllowedOfficialUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!AllowedOfficialUrls.Contains(url))
        {
            return false;
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(uri.Host)
            && string.IsNullOrEmpty(uri.UserInfo);
    }

    [RelayCommand(CanExecute = nameof(CanCheckUpgrades))]
    public async Task CheckUpgradesAsync(CancellationToken cancel = default)
    {
        if (_winGetService is null)
        {
            UpgradesStatusText = Loc.Get("Runtime_WinGetUnavailable");
            return;
        }

        IsCheckingUpgrades = true;
        UpgradesStatusText = Loc.Get("Uninstall_WinGetChecking");
        try
        {
            var availability = _winGetService.GetAvailability();
            if (availability.Status != WinGetAvailabilityStatus.Available)
            {
                Upgrades.Clear();
                OnPropertyChanged(nameof(HasUpgrades));
                UpgradesStatusText = Loc.Format("Uninstall_WinGetError", availability.Detail ?? Loc.Get("WinGetAvail_" + availability.Status));
                return;
            }

            var result = await _winGetService.CheckUpgradesAsync(cancel).ConfigureAwait(true);
            HasCheckedUpgrades = true;
            Upgrades.Clear();

            if (!result.Succeeded)
            {
                _lastFetchedUpgrades = [];
                OnPropertyChanged(nameof(HasUpgrades));
                UpgradesStatusText = Loc.Format("Uninstall_WinGetError", result.Detail ?? result.Error);
                return;
            }

            _lastFetchedUpgrades = result.Items.ToList();
            RebuildUpgradeRows();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            UpgradesStatusText = Loc.Format("Uninstall_WinGetError", ex.Message);
        }
        finally
        {
            IsCheckingUpgrades = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRequestWinGetAction))]
    private void InstallRuntime(RuntimeCatalogRow? row)
    {
        if (!CanRequestWinGetAction || row is null || row.IsPrivateAppDll || !WinGetPolicy.IsValidPackageId(row.WingetPackageId))
        {
            return;
        }

        _requestWinGetAction!(
            new RuntimeWinGetCommand(IsUpgrade: false, row.WingetPackageId!, row.DisplayName),
            () => { });
    }

    [RelayCommand(CanExecute = nameof(CanRequestWinGetAction))]
    private void UpgradePackage(WinGetUpgradeRow? row)
    {
        if (!CanRequestWinGetAction || row is null || !WinGetPolicy.IsValidPackageId(row.Id))
        {
            return;
        }

        _requestWinGetAction!(
            new RuntimeWinGetCommand(IsUpgrade: true, row.Id, row.Name),
            () => _ = CheckUpgradesAsync());
    }

    [RelayCommand]
    private void CopyWinget(object? target)
    {
        string? cmd = target switch
        {
            RuntimeCatalogRow runtime => BuildSafeWingetCommand(isUpgrade: false, runtime.WingetPackageId),
            WinGetUpgradeRow upgrade => BuildSafeWingetCommand(isUpgrade: true, upgrade.Id),
            _ => null,
        };

        if (cmd is null)
        {
            return;
        }

        _copyText?.Invoke(cmd);
        StatusText = Loc.Get("Toolbox_Copied");
    }

    private void RebuildUpgradeRows()
    {
        Upgrades.Clear();
        var ignored = _ignoreStore?.Load() ?? [];
        var hidden = 0;

        foreach (var item in _lastFetchedUpgrades)
        {
            if (ignored.Any(e =>
                string.Equals(e.PackageId, item.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.IgnoredVersion, item.AvailableVersion, StringComparison.OrdinalIgnoreCase)))
            {
                hidden++;
                continue;
            }

            var cmd = BuildSafeWingetCommand(isUpgrade: true, item.Id);
            var running = _isAppRunning?.Invoke(item.Name, item.Id) ?? false;
            Upgrades.Add(new WinGetUpgradeRow(
                item.Name,
                item.Id,
                item.InstalledVersion,
                item.AvailableVersion,
                item.Source,
                cmd,
                cmd is not null,
                running));
        }

        IgnoredCount = hidden;
        OnPropertyChanged(nameof(HasUpgrades));
        UpgradesStatusText = Upgrades.Count == 0
            ? Loc.Get("Uninstall_WinGetEmpty")
            : Loc.Format("Uninstall_WinGetCount", Upgrades.Count);
    }

    [RelayCommand]
    private void IgnoreUpgrade(WinGetUpgradeRow? row)
    {
        if (row is null || _ignoreStore is null)
        {
            return;
        }

        if (!_ignoreStore.Add(row.Id, row.AvailableVersion))
        {
            UpgradesStatusText = Loc.Format("Uninstall_WinGetError", "save failed");
            return;
        }

        RebuildUpgradeRows();
    }

    [RelayCommand]
    private void ClearIgnoredUpgrades()
    {
        if (_ignoreStore is null)
        {
            return;
        }

        if (!_ignoreStore.Clear())
        {
            UpgradesStatusText = Loc.Format("Uninstall_WinGetError", "save failed");
            return;
        }

        RebuildUpgradeRows();
    }

    [RelayCommand]
    private void OpenOfficialDownload(RuntimeCatalogRow? row) =>
        TryOpenOfficialUrl(row?.OfficialDownloadUrl);

    public bool TryOpenOfficialUrl(string? url)
    {
        if (!IsAllowedOfficialUrl(url))
        {
            StatusText = Loc.Get("Runtime_UrlRejected");
            return false;
        }

        _openOfficialUrl?.Invoke(url!);
        return true;
    }

    private void RebuildRuntimeRows()
    {
        var query = (SearchText ?? string.Empty).Trim();
        Runtimes.Clear();
        foreach (var row in _allRuntimes)
        {
            if (query.Length > 0
                && !row.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !row.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !(row.WingetPackageId?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                && !row.Guidance.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var isHighlighted = HighlightedRuntimeId is not null
                && string.Equals(row.Id, HighlightedRuntimeId, StringComparison.OrdinalIgnoreCase);
            Runtimes.Add(row with { IsHighlighted = isHighlighted });
        }

        OnPropertyChanged(nameof(HasRuntimes));
    }
}
