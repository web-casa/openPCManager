using System.Windows;
using System.Windows.Controls;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App.Views;

public partial class ToolboxView : UserControl
{
    public ToolboxView() => InitializeComponent();

    private void OnSaveByokClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is ToolboxViewModel vm)
        {
            var key = ByokApiKeyBox.Password;
            ByokApiKeyBox.Clear();
            vm.SaveByokConfig(string.IsNullOrWhiteSpace(key) ? null : key);
        }
    }
}
