using System.Windows.Controls;
using System.Windows.Threading;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App.Views;

public partial class NetworkView : UserControl
{
    private readonly DispatcherTimer _timer;

    public NetworkView()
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
        if (DataContext is NetworkViewModel vm)
        {
            vm.SampleTraffic();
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

            if (DataContext is NetworkViewModel vm)
            {
                _ = vm.EnsureLoadedAsync(TimeSpan.FromSeconds(10));
            }
        }
        else if (_timer.IsEnabled)
        {
            _timer.Stop();
        }
    }
}
