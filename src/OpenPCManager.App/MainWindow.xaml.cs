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
            var main = (MainViewModel)DataContext;
            Root.Children.Remove(main.IsClassic ? Simple : (UIElement)Classic);
            main.Overlay.PropertyChanged += (_, _) => FrostBackground(main);
            main.Palette.PropertyChanged += (_, _) => FrostBackground(main);
        };
        // Screenshot switches can open a dialog before the handlers above see it.
        Loaded += (_, _) => FrostBackground((MainViewModel)DataContext);
    }

    private void FrostBackground(MainViewModel main)
    {
        UIElement[] behind = main.IsClassic ? [Classic.Tabs, Classic.Body, Classic.Footer] : [Simple.Nav, Simple.Body];
        Glass.Frost(behind, main.Overlay.IsOpen || main.Palette.IsOpen);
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
