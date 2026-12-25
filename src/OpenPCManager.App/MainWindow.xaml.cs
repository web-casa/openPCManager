using System.Windows;
using System.Windows.Input;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App;

public partial class MainWindow
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            var classic = ((MainViewModel)DataContext).IsClassic;
            Root.Children.Remove(classic ? Simple : (UIElement)Classic);
        };
    }

    private void HandleShortcuts(object sender, KeyEventArgs e)
    {
        var main = (MainViewModel)DataContext;
        if (e.Key == Key.Escape && main.Overlay.IsOpen)
        {
            main.Overlay.CloseCommand.Execute(null);
        }
        else if (e.Key == Key.Escape && main.Palette.IsOpen)
        {
            main.Palette.CloseCommand.Execute(null);
        }
        else if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control && !main.IsClassic && !main.Overlay.IsOpen)
        {
            main.Palette.OpenCommand.Execute(null);
        }
        else
        {
            return;
        }

        e.Handled = true;
    }
}
