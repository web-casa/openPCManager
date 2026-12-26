using System.Windows;
using Microsoft.Win32;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App.Views;

public partial class PlansView
{
    public PlansView() => InitializeComponent();

    private void OnOpenPlan(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Loc.Get("Plan_Filter") };
        if (DataContext is MainViewModel main && dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            main.Plans.OpenFile(dialog.FileName);
        }
    }
}
