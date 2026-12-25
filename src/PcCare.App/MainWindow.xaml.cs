using System.Windows;
using PcCare.App.ViewModels;
using PcCare.Core;

namespace PcCare.App;

public partial class MainWindow
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            var classic = ((MainViewModel)DataContext).SelectedShell == ShellMode.Classic;
            Root.Children.Remove(classic ? Simple : (UIElement)Classic);
        };
    }
}
