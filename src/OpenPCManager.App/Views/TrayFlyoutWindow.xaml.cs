using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App.Views;

public partial class TrayFlyoutWindow : Window
{
    private readonly DispatcherTimer _timer;

    public TrayFlyoutWindow(TrayViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => viewModel.Refresh();
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue)
            {
                viewModel.Refresh();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        };
        Deactivated += (_, _) =>
        {
            if (!StayOpenForScreenshot)
            {
                LastDeactivatedTick = Environment.TickCount64;
                Hide();
            }
        };
        ContentRendered += (_, _) => PositionNearTray();
        SizeChanged += (_, _) =>
        {
            if (IsVisible)
            {
                PositionNearTray();
            }
        };
        Closed += (_, _) => _timer.Stop();
    }

    public bool StayOpenForScreenshot { get; set; }
    public long LastDeactivatedTick { get; private set; }

    public void PositionNearTray()
    {
        UpdateLayout();
        var area = SystemParameters.WorkArea;
        var w = ActualWidth > 0 ? ActualWidth : Width;
        var h = ActualHeight > 0 ? ActualHeight : 420;
        var rawLeft = area.Right - w - 12;
        var rawTop = area.Bottom - h - 12;
        Left = Math.Clamp(rawLeft, area.Left, Math.Max(area.Left, area.Right - w));
        Top = Math.Clamp(rawTop, area.Top, Math.Max(area.Top, area.Bottom - h));
    }

    private void HandleKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !StayOpenForScreenshot)
        {
            Hide();
            e.Handled = true;
        }
    }
}
