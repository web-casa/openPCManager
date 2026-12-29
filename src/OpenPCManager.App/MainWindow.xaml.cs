using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using OpenPCManager.App.ViewModels;
using OpenPCManager.App.Views;

namespace OpenPCManager.App;

public partial class MainWindow
{
    private MainViewModel? _boundMain;
    private SimpleShell? _simple;
    private ClassicShell? _classic;
    private PropertyChangedEventHandler? _overlayChanged;
    private PropertyChangedEventHandler? _paletteChanged;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            DetachBoundMain();
            if (DataContext is not MainViewModel main)
            {
                if (_classic is not null)
                {
                    _classic.Visibility = Visibility.Collapsed;
                    _classic.DataContext = null;
                }

                if (_simple is not null)
                {
                    _simple.Visibility = Visibility.Collapsed;
                    _simple.DataContext = null;
                }

                return;
            }

            _boundMain = main;
            // Cache each shell lazily per MainWindow so Classic <-> Simple toggles never recreate
            // PagesView or Wpf.Ui.Controls.TitleBar (whose window subscriptions otherwise retain
            // detached visual trees for the lifetime of the reused MainWindow).
            if (main.IsClassic)
            {
                if (_simple is not null)
                {
                    _simple.Visibility = Visibility.Collapsed;
                    _simple.DataContext = null;
                }

                if (_classic is null)
                {
                    _classic = new ClassicShell();
                    ShellHost.Children.Add(_classic);
                }

                _classic.DataContext = main;
                _classic.Visibility = Visibility.Visible;
            }
            else
            {
                if (_classic is not null)
                {
                    _classic.Visibility = Visibility.Collapsed;
                    _classic.DataContext = null;
                }

                if (_simple is null)
                {
                    _simple = new SimpleShell();
                    ShellHost.Children.Add(_simple);
                }

                _simple.DataContext = main;
                _simple.Visibility = Visibility.Visible;
            }

            // The simple interface folds its navigation away; the classic tabs need their width.
            (MinWidth, MinHeight) = main.IsClassic ? (900, 600) : (720, 540);
            Dialogs.SetScale(main.IsClassic ? main.ClassicScale : 1);
            _overlayChanged = (_, e) =>
            {
                FrostBackground(main);
                if (e.PropertyName == nameof(OverlayViewModel.IsOpen))
                {
                    KeepFocus(main.Overlay.IsOpen);
                }
            };
            _paletteChanged = (_, e) =>
            {
                FrostBackground(main);
                if (e.PropertyName == nameof(PaletteViewModel.IsOpen))
                {
                    KeepFocus(main.Palette.IsOpen);
                }
            };
            main.Overlay.PropertyChanged += _overlayChanged;
            main.Palette.PropertyChanged += _paletteChanged;
            FrostBackground(main);
        };
        // Screenshot switches can open a dialog before the handlers above see it.
        Loaded += (_, _) =>
        {
            if (DataContext is MainViewModel main)
            {
                FrostBackground(main);
            }
        };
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
                if (OnMinimizeToTray is not null)
                {
                    OnMinimizeToTray();
                }
                else
                {
                    e.Cancel = true;
                    Hide();
                }
            }
        };
        Closed += (_, _) =>
        {
            DetachBoundMain();
            if (_classic is not null)
            {
                TitleBarCleanup.DetachUnloaded(_classic);
                _classic.DataContext = null;
            }

            if (_simple is not null)
            {
                TitleBarCleanup.DetachUnloaded(_simple);
                _simple.DataContext = null;
            }

            ShellHost.Children.Clear();
            _simple = null;
            _classic = null;
            _focusedBefore = null;
            ShouldMinimizeToTray = null;
            OnMinimizeToTray = null;
            DataContext = null;
        };
    }

    public Action? OnMinimizeToTray { get; set; }

    public Func<bool>? ShouldMinimizeToTray { get; set; }

    private IInputElement? _focusedBefore;

    private void DetachBoundMain()
    {
        if (_boundMain is not null)
        {
            if (_overlayChanged is not null)
            {
                _boundMain.Overlay.PropertyChanged -= _overlayChanged;
            }

            if (_paletteChanged is not null)
            {
                _boundMain.Palette.PropertyChanged -= _paletteChanged;
            }
        }

        _overlayChanged = null;
        _paletteChanged = null;
        _boundMain = null;
    }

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
        UIElement[] behind = main.IsClassic && _classic is not null
            ? [_classic.SkyHost, _classic.Tabs, _classic.Hero, _classic.Body, _classic.Footer]
            : _simple is not null
                ? [_simple.Nav, _simple.Body]
                : [];
        if (behind.Length > 0)
        {
            Glass.Frost(behind, main.Overlay.IsOpen || main.Palette.IsOpen);
        }
    }

    private void HandleShortcuts(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel main)
        {
            return;
        }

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
