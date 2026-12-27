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
                Hide();
            }
        };
        Closed += (_, _) => _timer.Stop();
    }

    public bool StayOpenForScreenshot { get; set; }

    public void PositionNearTray()
    {
        UpdateLayout();
        var area = SystemParameters.WorkArea;
        var w = ActualWidth > 0 ? ActualWidth : Width;
        var h = ActualHeight > 0 ? ActualHeight : 320;
        Left = area.Right - w - 12;
        Top = area.Bottom - h - 12;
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
