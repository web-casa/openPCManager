using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;

namespace OpenPCManager.App.ViewModels;

/// <summary>ViewModel for the compact system tray quick panel (Concept #9).</summary>
public sealed partial class TrayViewModel : ObservableObject
{
    private readonly ISystemMeter _meter;
    private readonly Func<HealthSnapshot> _getSnapshot;
    private readonly Func<(bool Monitoring, int Recorded, int Blocked)> _getPopupStats;
    private readonly Action<Page> _openPage;
    private readonly Action _showMain;
    private readonly Action _exitApp;
    private readonly Func<bool>? _isMonitorVisible;
    private readonly Action? _toggleMonitor;
    private readonly Func<string?>? _getLastBootText;
    private readonly Action? _openBootTrend;

    public TrayViewModel(
        ISystemMeter meter,
        Func<HealthSnapshot> getSnapshot,
        Func<(bool Monitoring, int Recorded, int Blocked)> getPopupStats,
        Action<Page> openPage,
        Action showMain,
        Action exitApp,
        Func<bool>? isMonitorVisible = null,
        Action? toggleMonitor = null,
        Func<string?>? getLastBootText = null,
        Action? openBootTrend = null)
    {
        _meter = meter;
        _getSnapshot = getSnapshot;
        _getPopupStats = getPopupStats;
        _openPage = openPage;
        _showMain = showMain;
        _exitApp = exitApp;
        _isMonitorVisible = isMonitorVisible;
        _toggleMonitor = toggleMonitor;
        _getLastBootText = getLastBootText;
        _openBootTrend = openBootTrend;
        Refresh();
    }

    [ObservableProperty]
    public partial int Score { get; private set; }

    [ObservableProperty]
    public partial Weather Weather { get; private set; } = Weather.Clear;

    [ObservableProperty]
    public partial string WeatherText { get; private set; } = "";

    [ObservableProperty]
    public partial string ScoreTitle { get; private set; } = "";

    [ObservableProperty]
    public partial string CpuText { get; private set; } = "—";

    [ObservableProperty]
    public partial string MemoryText { get; private set; } = "—";

    [ObservableProperty]
    public partial string DiskFreeText { get; private set; } = "—";

    [ObservableProperty]
    public partial double CpuRatio { get; private set; }

    [ObservableProperty]
    public partial double MemoryRatio { get; private set; }

    [ObservableProperty]
    public partial double DiskUsedRatio { get; private set; }

    [ObservableProperty]
    public partial string PopupStatusText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsDesktopMonitorVisible { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastBoot))]
    public partial string? LastBootText { get; private set; }

    public bool HasLastBoot => !string.IsNullOrEmpty(LastBootText);

    public bool HasMonitorToggle => _toggleMonitor is not null;

    public string MonitorToggleText => Loc.Get(IsDesktopMonitorVisible ? "Tray_MonitorHide" : "Tray_MonitorShow");

    partial void OnIsDesktopMonitorVisibleChanged(bool value) =>
        OnPropertyChanged(nameof(MonitorToggleText));

    public void Refresh()
    {
        var snap = _getSnapshot();
        Score = snap.Score;
        Weather = snap.Weather;
        WeatherText = Loc.Get("Weather_" + snap.Weather);
        ScoreTitle = Loc.Format("Tray_ScoreLabel", snap.Score);

        try
        {
            var sample = _meter.Sample();
            var cpu = sample.CpuPercent is double c ? Math.Clamp(c, 0, 100) : (double?)null;
            CpuText = cpu is double cv ? $"{cv:0}%" : "—";
            CpuRatio = cpu is double cr ? cr / 100.0 : 0;

            if (sample.MemoryTotal > 0)
            {
                var ramPct = Math.Clamp(100.0 * sample.MemoryUsed / sample.MemoryTotal, 0, 100);
                MemoryText = $"{ramPct:0}%";
                MemoryRatio = ramPct / 100.0;
            }
            else
            {
                MemoryText = "—";
                MemoryRatio = 0;
            }

            if (sample.DiskTotal > 0)
            {
                var freeBytes = Math.Max(0, sample.DiskTotal - sample.DiskUsed);
                DiskFreeText = Text.Size(freeBytes);
                DiskUsedRatio = Math.Clamp((double)sample.DiskUsed / sample.DiskTotal, 0, 1);
            }
            else
            {
                DiskFreeText = "—";
                DiskUsedRatio = 0;
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            CpuText = "—";
            MemoryText = "—";
            DiskFreeText = "—";
            CpuRatio = 0;
            MemoryRatio = 0;
            DiskUsedRatio = 0;
        }

        var (monitoring, recorded, blocked) = _getPopupStats();
        PopupStatusText = monitoring
            ? Loc.Format("Tray_PopupActive", recorded, blocked)
            : Loc.Get("Tray_PopupPaused");

        if (_isMonitorVisible is not null)
        {
            IsDesktopMonitorVisible = _isMonitorVisible();
            OnPropertyChanged(nameof(MonitorToggleText));
        }

        LastBootText = _getLastBootText?.Invoke();
    }

    [RelayCommand]
    private void OpenBootTrend()
    {
        if (_openBootTrend is not null)
        {
            _openBootTrend();
        }
        else
        {
            _openPage(Page.Startup);
        }
    }

    [RelayCommand]
    private void QuickCheck() => _openPage(Page.Home);

    [RelayCommand]
    private void ToggleMonitor()
    {
        if (_toggleMonitor is null)
        {
            return;
        }

        _toggleMonitor();
        if (_isMonitorVisible is not null)
        {
            IsDesktopMonitorVisible = _isMonitorVisible();
            OnPropertyChanged(nameof(MonitorToggleText));
        }
    }

    [RelayCommand]
    private void OpenPage(Page page) => _openPage(page);

    [RelayCommand]
    private void ShowMain() => _showMain();

    [RelayCommand]
    private void Exit() => _exitApp();
}
