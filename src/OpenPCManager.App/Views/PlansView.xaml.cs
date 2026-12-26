using System.Windows;
using Microsoft.Win32;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App.Views;

public partial class PlansView
{
    public PlansView() => InitializeComponent();

    private async void OnOpenPlan(object sender, RoutedEventArgs e)
    {
        // Only the names are translated; the patterns must reach Windows as they are.
        var dialog = new OpenFileDialog { Filter = $"{Loc.Get("Plan_Files")}|*.json|{Loc.Get("Plan_AllFiles")}|*.*" };
        if (DataContext is MainViewModel main && dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            await main.Plans.OpenFileAsync(dialog.FileName);
        }
    }
}
