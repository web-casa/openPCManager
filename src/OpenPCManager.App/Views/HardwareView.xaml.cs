using System.Windows.Controls;
using System.Windows.Threading;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App.Views;

public partial class HardwareView : UserControl
{
    private readonly DispatcherTimer _timer;

    public HardwareView()
    {
        InitializeComponent();
        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _timer.Tick += OnTick;
        Loaded += (_, _) => UpdateTimer();
        IsVisibleChanged += (_, _) => UpdateTimer();
        Unloaded += (_, _) => _timer.Stop();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (DataContext is HardwareViewModel vm)
        {
            vm.SampleMetrics();
        }
    }

    private void UpdateTimer()
    {
        if (IsLoaded && IsVisible)
        {
            if (!_timer.IsEnabled)
            {
                _timer.Start();
            }
        }
        else if (_timer.IsEnabled)
        {
            _timer.Stop();
        }
    }
}
