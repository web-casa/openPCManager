using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;

namespace OpenPCManager.App.ViewModels;

/// <summary>ViewModel for the compact system tray quick panel.</summary>
public sealed partial class TrayViewModel : ObservableObject
{
    private readonly ISystemMeter _meter;
    private readonly Func<HealthSnapshot> _getSnapshot;
    private readonly Func<(bool Monitoring, int Recorded, int Blocked)> _getPopupStats;
    private readonly Action<Page> _openPage;
    private readonly Action _showMain;
    private readonly Action _exitApp;

    public TrayViewModel(
        ISystemMeter meter,
        Func<HealthSnapshot> getSnapshot,
        Func<(bool Monitoring, int Recorded, int Blocked)> getPopupStats,
        Action<Page> openPage,
        Action showMain,
        Action exitApp)
    {
        _meter = meter;
        _getSnapshot = getSnapshot;
        _getPopupStats = getPopupStats;
        _openPage = openPage;
        _showMain = showMain;
        _exitApp = exitApp;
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
    public partial string PopupStatusText { get; private set; } = "";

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
            CpuText = sample.CpuPercent is double cpu ? $"{cpu:0}%" : "—";
            MemoryText = sample.MemoryTotal > 0 ? $"{100.0 * sample.MemoryUsed / sample.MemoryTotal:0}%" : "—";
            var freeBytes = Math.Max(0, sample.DiskTotal - sample.DiskUsed);
            DiskFreeText = sample.DiskTotal > 0 ? Text.Size(freeBytes) : "—";
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            CpuText = "—";
            MemoryText = "—";
            DiskFreeText = "—";
        }

        var (monitoring, recorded, blocked) = _getPopupStats();
        PopupStatusText = monitoring
            ? Loc.Format("Tray_PopupActive", recorded, blocked)
            : Loc.Get("Tray_PopupPaused");
    }

    [RelayCommand]
    private void OpenPage(Page page) => _openPage(page);

    [RelayCommand]
    private void ShowMain() => _showMain();

    [RelayCommand]
    private void Exit() => _exitApp();
}
