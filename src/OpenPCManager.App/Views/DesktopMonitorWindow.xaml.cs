using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenPCManager.Core;

namespace OpenPCManager.App.Views;

/// <summary>
/// Optional lightweight floating desktop orb widget (off by default).
/// Supports Memory (liquid fill), Network (live throughput ring), Game (high-contrast obsidian HUD),
/// and Overview (dual concentric arcs) modes, plus drag/snap, scroll-wheel mode cycling,
/// rich context menu, and hover-only close button.
/// </summary>
public partial class DesktopMonitorWindow : Window
{
    private static readonly SolidColorBrush GameSurfaceBrush = Freeze(Color.FromArgb(0xEC, 0x0F, 0x17, 0x2A));
    private static readonly SolidColorBrush GameTextBrush = Freeze(Color.FromRgb(0xF8, 0xFA, 0xFC));
    private static readonly SolidColorBrush GameSubTextBrush = Freeze(Color.FromRgb(0xCB, 0xD5, 0xE1));
    private static readonly SolidColorBrush GameAccentGoodBrush = Freeze(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly SolidColorBrush GameAccentWarnBrush = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush GameAccentDangerBrush = Freeze(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush GameAccentBrandBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));

    private readonly ISystemMeter _meter;
    private readonly DesktopMonitorSettings _settings;
    private readonly Action _openMain;
    private readonly Action _saveSettings;
    private readonly Action? _onOpenFlyout;
    private readonly Action? _onCloseRequested;
    private readonly Action<DesktopMonitorMode>? _onModeChanged;
    private readonly Action? _onOpenBoost;
    private readonly Action? _onOpenNetwork;
    private readonly DispatcherTimer _timer;
    private ResourceSample? _lastSample;

    public DesktopMonitorWindow(
        ISystemMeter meter,
        DesktopMonitorSettings settings,
        Action openMain,
        Action saveSettings,
        Action? onOpenFlyout = null,
        Action? onCloseRequested = null,
        Action<DesktopMonitorMode>? onModeChanged = null,
        Action? onOpenBoost = null,
        Action? onOpenNetwork = null)
    {
        InitializeComponent();
        _meter = meter;
        _settings = settings;
        _openMain = openMain;
        _saveSettings = saveSettings;
        _onOpenFlyout = onOpenFlyout;
        _onCloseRequested = onCloseRequested;
        _onModeChanged = onModeChanged;
        _onOpenBoost = onOpenBoost;
        _onOpenNetwork = onOpenNetwork;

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
        SyncModeMenuChecks(clean.Mode);
        RenderCurrent();
    }

    public void RefreshVisuals() => RenderCurrent();

    private void SyncModeMenuChecks(DesktopMonitorMode mode)
    {
        ModeMemoryMenuItem.IsChecked = mode == DesktopMonitorMode.Memory;
        ModeNetworkMenuItem.IsChecked = mode == DesktopMonitorMode.Network;
        ModeGameMenuItem.IsChecked = mode == DesktopMonitorMode.Game;
        ModeOverviewMenuItem.IsChecked = mode == DesktopMonitorMode.Overview;
    }

    private void RestorePosition()
    {
        var area = SystemParameters.WorkArea;
        var workRect = new MonitorRect(area.Left, area.Top, area.Width, area.Height);
        var defaultLeft = area.Right - Width - 24;
        var defaultTop = area.Top + 28;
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
            _lastSample = _meter.Sample();
            RenderCurrent();
        }
        catch (Exception)
        {
            // Keep last displayed reading if a live counter read fails transiently.
        }
    }

    private void RenderCurrent()
    {
        var sample = _lastSample ?? new ResourceSample(0, 0, 1, 0, 1, 0, 0);
        var mode = _settings.Mode;
        var modeLabel = GetModeLabel(mode);
        var readout = DesktopMonitorFormatter.Format(
            mode,
            sample,
            modeLabel,
            Loc.Get("Meter_Memory"),
            Loc.Get("Meter_Cpu"),
            Loc.Get("DesktopMonitor_NetShort"));

        var isGame = mode == DesktopMonitorMode.Game;
        var accent = ResolveToneBrush(readout.ToneKey, isGame);

        // Surface & foreground contrast
        if (isGame)
        {
            OrbShadow.Fill = GameSurfaceBrush;
            OrbFillBase.Fill = GameSurfaceBrush;
            PrimaryText.Foreground = GameTextBrush;
            SecondaryText.Foreground = GameSubTextBrush;
            TertiaryText.Foreground = GameSubTextBrush;
        }
        else
        {
            var surface = TryFindResource("SurfaceBrush") as Brush ?? Brushes.White;
            var ink = TryFindResource("InkBrush") as Brush ?? Brushes.Black;
            var inkSoft = TryFindResource("InkSoftBrush") as Brush ?? Brushes.Gray;
            OrbShadow.Fill = surface;
            OrbFillBase.Fill = surface;
            PrimaryText.Foreground = ink;
            SecondaryText.Foreground = inkSoft;
            TertiaryText.Foreground = inkSoft;
        }

        // Outer progress arc (aligned precisely with the 56px track centerline: radius 26.75 in 60x60 host)
        OuterArc.Stroke = accent;
        OuterArc.Data = BuildArcGeometry(30, 30, 26.75, readout.PrimaryRatio);

        // Memory liquid fill
        if (mode == DesktopMonitorMode.Memory)
        {
            MemoryLiquid.Visibility = Visibility.Visible;
            MemoryLiquid.Fill = accent;
            MemoryLiquid.Height = Math.Clamp(readout.PrimaryRatio, 0, 1) * 53.0;
        }
        else
        {
            MemoryLiquid.Visibility = Visibility.Collapsed;
        }

        // Dual concentric ring in Overview mode (aligned with 46px track centerline: radius 22.1)
        if (mode == DesktopMonitorMode.Overview)
        {
            InnerTrack.Visibility = Visibility.Visible;
            InnerArc.Visibility = Visibility.Visible;
            InnerArc.Stroke = TryFindResource("BrandBrush") as Brush ?? GameAccentBrandBrush;
            InnerArc.Data = BuildArcGeometry(30, 30, 22.1, readout.SecondaryRatio);
        }
        else
        {
            InnerTrack.Visibility = Visibility.Collapsed;
            InnerArc.Visibility = Visibility.Collapsed;
            InnerArc.Data = null;
        }

        // Compact typography tuned per mode for the 56px sphere (mode label stays in ToolTip / context menu)
        PrimaryText.FontSize = mode switch
        {
            DesktopMonitorMode.Network => 10,
            DesktopMonitorMode.Game => 10.5,
            DesktopMonitorMode.Overview => 12.5,
            _ => 14.5,
        };
        PrimaryText.LineHeight = mode switch
        {
            DesktopMonitorMode.Network => 11.5,
            DesktopMonitorMode.Game => 12,
            DesktopMonitorMode.Overview => 13.5,
            _ => 15.5,
        };
        SecondaryText.FontSize = mode switch
        {
            DesktopMonitorMode.Network => 9,
            DesktopMonitorMode.Game => 9.5,
            DesktopMonitorMode.Overview => 8,
            _ => 8.5,
        };

        PrimaryText.Text = readout.PrimaryText;
        SecondaryText.Text = readout.SecondaryText;
        if (mode == DesktopMonitorMode.Overview && !string.IsNullOrEmpty(readout.TertiaryText))
        {
            TertiaryText.Text = readout.TertiaryText;
            TertiaryText.Visibility = Visibility.Visible;
        }
        else
        {
            TertiaryText.Text = "";
            TertiaryText.Visibility = Visibility.Collapsed;
        }

        ToolTip = readout.TooltipSummary;
    }

    private Brush ResolveToneBrush(string toneKey, bool isGame)
    {
        if (isGame)
        {
            return toneKey switch
            {
                "Danger" => GameAccentDangerBrush,
                "Warn" => GameAccentWarnBrush,
                "Brand" => GameAccentBrandBrush,
                _ => GameAccentGoodBrush,
            };
        }

        var key = toneKey switch
        {
            "Danger" => "DangerBrush",
            "Warn" => "WarnBrush",
            "Brand" => "BrandBrush",
            _ => "GoodBrush",
        };
        return TryFindResource(key) as Brush ?? GameAccentGoodBrush;
    }

    private static string GetModeLabel(DesktopMonitorMode mode) => mode switch
    {
        DesktopMonitorMode.Network => Loc.Get("DesktopMonitor_Mode_Network"),
        DesktopMonitorMode.Game => Loc.Get("DesktopMonitor_Mode_Game"),
        DesktopMonitorMode.Overview => Loc.Get("DesktopMonitor_Mode_Overview"),
        _ => Loc.Get("DesktopMonitor_Mode_Memory"),
    };

    private static Geometry? BuildArcGeometry(double cx, double cy, double radius, double ratio)
    {
        var clamped = Math.Clamp(ratio, 0, 1);
        if (clamped <= 0.005)
        {
            return null;
        }

        // Leave a tiny gap at 100% so ArcTo start/end never coincide and disappear.
        var angleDeg = clamped >= 0.999 ? 359.5 : clamped * 360.0;
        var startRad = -Math.PI / 2.0;
        var endRad = startRad + angleDeg * Math.PI / 180.0;

        var start = new Point(cx + radius * Math.Cos(startRad), cy + radius * Math.Sin(startRad));
        var end = new Point(cx + radius * Math.Cos(endRad), cy + radius * Math.Sin(endRad));
        var isLargeArc = angleDeg > 180.0;

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(start, isFilled: false, isClosed: false);
            ctx.ArcTo(end, new Size(radius, radius), 0, isLargeArc, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }

        geo.Freeze();
        return geo;
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void SetMode(DesktopMonitorMode mode)
    {
        if (_settings.Mode == mode)
        {
            return;
        }

        _settings.Mode = mode;
        SyncModeMenuChecks(mode);
        RenderCurrent();
        _saveSettings();
        _onModeChanged?.Invoke(mode);
    }

    private void HandleSelectMemoryMode(object sender, RoutedEventArgs e) => SetMode(DesktopMonitorMode.Memory);
    private void HandleSelectNetworkMode(object sender, RoutedEventArgs e) => SetMode(DesktopMonitorMode.Network);
    private void HandleSelectGameMode(object sender, RoutedEventArgs e) => SetMode(DesktopMonitorMode.Game);
    private void HandleSelectOverviewMode(object sender, RoutedEventArgs e) => SetMode(DesktopMonitorMode.Overview);

    private void HandleMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var delta = e.Delta > 0 ? -1 : 1;
        SetMode(DesktopMonitorFormatter.NextMode(_settings.Mode, delta));
        e.Handled = true;
    }

    private void HandleMouseEnter(object sender, MouseEventArgs e) => CloseBadge.Opacity = 1;

    private void HandleMouseLeave(object sender, MouseEventArgs e) => CloseBadge.Opacity = 0;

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

    private void HandleOpenBoost(object sender, RoutedEventArgs e)
    {
        if (_onOpenBoost is not null)
        {
            _onOpenBoost();
        }
        else
        {
            _openMain();
        }
    }

    private void HandleOpenNetwork(object sender, RoutedEventArgs e)
    {
        if (_onOpenNetwork is not null)
        {
            _onOpenNetwork();
        }
        else
        {
            _openMain();
        }
    }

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
}
