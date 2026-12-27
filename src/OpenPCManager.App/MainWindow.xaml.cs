using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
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
            // The simple interface folds its navigation away; the classic tabs need their width.
            (MinWidth, MinHeight) = main.IsClassic ? (900, 600) : (720, 540);
            Dialogs.SetScale(main.IsClassic ? main.ClassicScale : 1);
            main.Overlay.PropertyChanged += (_, e) =>
            {
                FrostBackground(main);
                if (e.PropertyName == nameof(OverlayViewModel.IsOpen))
                {
                    KeepFocus(main.Overlay.IsOpen);
                }
            };
            main.Palette.PropertyChanged += (_, e) =>
            {
                FrostBackground(main);
                if (e.PropertyName == nameof(PaletteViewModel.IsOpen))
                {
                    KeepFocus(main.Palette.IsOpen);
                }
            };
        };
        // Screenshot switches can open a dialog before the handlers above see it.
        Loaded += (_, _) => FrostBackground((MainViewModel)DataContext);
        Closing += (_, e) =>
        {
            if (DataContext is MainViewModel main && main.Overlay.IsRunning)
            {
                // Request cooperative stop instead of killing an in-flight delete or quarantine commit.
                main.Overlay.CancelRunCommand.Execute(null);
                e.Cancel = true;
                return;
            }

            if (ShouldMinimizeToTray?.Invoke() == true)
            {
                e.Cancel = true;
                Hide();
            }
        };
        Closed += (_, _) => _focusedBefore = null;
    }

    public Func<bool>? ShouldMinimizeToTray { get; set; }

    private IInputElement? _focusedBefore;

    // Closing a dialog returns the keyboard to the control that opened it.
    private void KeepFocus(bool opened)
    {
        if (opened)
        {
            _focusedBefore = Keyboard.FocusedElement;
        }
        else if (_focusedBefore is UIElement previous)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (previous.IsVisible)
                {
                    Keyboard.Focus(previous);
                }
            });
        }
    }

    private void FrostBackground(MainViewModel main)
    {
        UIElement[] behind = main.IsClassic ? [Classic.SkyHost, Classic.Tabs, Classic.Hero, Classic.Body, Classic.Footer] : [Simple.Nav, Simple.Body];
        Glass.Frost(behind, main.Overlay.IsOpen || main.Palette.IsOpen);
    }

    private void HandleShortcuts(object sender, KeyEventArgs e)
    {
        var main = (MainViewModel)DataContext;
        if (e.Key == Key.Escape && main.Overlay.IsOpen)
        {
            if (main.Overlay.IsRunning)
            {
                main.Overlay.CancelRunCommand.Execute(null);
            }
            else
            {
                main.Overlay.CloseCommand.Execute(null);
            }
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
