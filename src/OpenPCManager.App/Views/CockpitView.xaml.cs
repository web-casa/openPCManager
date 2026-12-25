using System.Windows.Controls;
using System.Windows.Threading;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App.Views;

public partial class CockpitView : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public CockpitView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Model?.Tick();
        // Nothing is read until the page is shown, and the meters stop when it is left.
        IsVisibleChanged += (_, _) => Apply();
        Unloaded += (_, _) => _timer.Stop();
    }

    private CockpitViewModel? Model => (DataContext as MainViewModel)?.Cockpit;

    private async void Apply()
    {
        if (!IsVisible || Model is not { } model)
        {
            _timer.Stop();
            return;
        }

        model.Tick();
        _timer.Start();
        await model.LoadAsync();
    }
}
