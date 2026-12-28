using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenPCManager.Core;

namespace OpenPCManager.App.Views;

/// <summary>
/// Optional lightweight floating desktop status strip widget (Concept #9, off by default).
/// Displays live CPU, RAM, and network throughput, supports drag/snap, right-click menu,
/// double-click to open main window, and an inline close button.
/// </summary>
public partial class DesktopMonitorWindow : Window
{
    private readonly ISystemMeter _meter;
    private readonly DesktopMonitorSettings _settings;
    private readonly Action _openMain;
    private readonly Action _saveSettings;
    private readonly Action? _onOpenFlyout;
    private readonly Action? _onCloseRequested;
    private readonly DispatcherTimer _timer;

    public DesktopMonitorWindow(
        ISystemMeter meter,
        DesktopMonitorSettings settings,
        Action openMain,
        Action saveSettings,
        Action? onOpenFlyout = null,
        Action? onCloseRequested = null)
    {
        InitializeComponent();
        _meter = meter;
        _settings = settings;
        _openMain = openMain;
        _saveSettings = saveSettings;
        _onOpenFlyout = onOpenFlyout;
        _onCloseRequested = onCloseRequested;

        ApplySettings();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => SampleNow();
        Loaded += (_, _) =>
        {
            if (!StayOpenForScreenshot)
            {
                RestorePosition();
            }

            SampleNow();
            if (!StayOpenForScreenshot)
            {
                _timer.Start();
            }
        };
        Closed += (_, _) => _timer.Stop();
    }

    public bool StayOpenForScreenshot { get; set; }

    public void ApplySettings()
    {
        var clean = _settings.Sanitize();
        Topmost = clean.TopMost;
        Opacity = Math.Clamp(clean.Opacity, 0.5, 1.0);
        AlwaysOnTopMenuItem.IsChecked = clean.TopMost;
    }

    private void RestorePosition()
    {
        var area = SystemParameters.WorkArea;
        var workRect = new MonitorRect(area.Left, area.Top, area.Width, area.Height);
        var defaultLeft = area.Right - Width - 20;
        var defaultTop = area.Top + 20;
        var clamped = DesktopMonitorLayout.ClampToWorkArea(
            _settings.Left ?? defaultLeft,
            _settings.Top ?? defaultTop,
            Width,
            Height,
            workRect);
        Left = clamped.Left;
        Top = clamped.Top;
    }

    private void SampleNow()
    {
        try
        {
            var sample = _meter.Sample();
            var cpu = Math.Clamp(sample.CpuPercent ?? 0, 0, 100);
            CpuText.Text = $"{cpu:0}%";
            var ramPct = sample.MemoryTotal > 0 ? Math.Clamp(sample.MemoryUsed * 100.0 / sample.MemoryTotal, 0, 100) : 0;
            RamText.Text = $"{ramPct:0}%";
            NetText.Text = FormatCompactRate(sample.DownPerSecond + sample.UpPerSecond);

            var brushKey = (cpu >= 90 || ramPct >= 92) ? "DangerBrush"
                : (cpu >= 70 || ramPct >= 80) ? "WarnBrush"
                : "GoodBrush";
            if (TryFindResource(brushKey) is Brush brush)
            {
                HealthDot.Fill = brush;
            }
        }
        catch (Exception)
        {
            // Keep last displayed reading if a live counter read fails transiently.
        }
    }

    private void HandleDragMove(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 1 || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
            var area = SystemParameters.WorkArea;
            var workRect = new MonitorRect(area.Left, area.Top, area.Width, area.Height);
            var clamped = DesktopMonitorLayout.ClampToWorkArea(Left, Top, Width, Height, workRect);
            var edge = DesktopMonitorLayout.SnapEdge(clamped.Left, clamped.Top, Width, Height, workRect);
            var snapped = DesktopMonitorLayout.ApplyEdgeSnap(clamped.Left, clamped.Top, Width, Height, workRect, edge);
            Left = snapped.Left;
            Top = snapped.Top;
            _settings.Left = Left;
            _settings.Top = Top;
            _saveSettings();
        }
        catch (InvalidOperationException)
        {
            // Ignore transient DragMove state errors.
        }
    }

    private void HandleDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _openMain();
        e.Handled = true;
    }

    private void HandleOpenFlyout(object sender, RoutedEventArgs e)
    {
        if (_onOpenFlyout is not null)
        {
            _onOpenFlyout();
        }
        else
        {
            _openMain();
        }
    }

    private void HandleOpenMain(object sender, RoutedEventArgs e) => _openMain();

    private void HandleToggleTopMost(object sender, RoutedEventArgs e)
    {
        _settings.TopMost = !_settings.TopMost;
        ApplySettings();
        _saveSettings();
    }

    private void HandleCloseClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_onCloseRequested is not null)
        {
            _onCloseRequested();
        }
        else
        {
            Close();
        }
    }

    private static string FormatCompactRate(long bytesPerSec) => bytesPerSec switch
    {
        >= 1_048_576 => $"{bytesPerSec / 1_048_576.0:0.0}M",
        >= 1024 => $"{bytesPerSec / 1024.0:0}K",
        _ => $"{Math.Max(0, bytesPerSec)}B",
    };
}
