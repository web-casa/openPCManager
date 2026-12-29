using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using OpenPCManager.App.ViewModels;
using Page = OpenPCManager.App.ViewModels.Page;

namespace OpenPCManager.App.Views;

public partial class ClassicShell
{
    // Tall enough for the tabs and the result together. On other pages the header simply shows less of
    // the same sky, so moving between pages never swaps the picture.
    private double _skyHeight = 430;
    private MainViewModel? _boundMain;
    private PropertyChangedEventHandler? _pageChanged;
    private PagesView? _pagesView;
    private Page? _activeNonHomePage;

    public ClassicShell()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            // Shorter than the design minimum only happens on small screens: shrink the sun so
            // the list below still has room.
            var compact = e.NewSize.Height < 600 * (Hero.LayoutTransform as ScaleTransform)?.ScaleX
                || e.NewSize.Height < 600;
            Hero.MinHeight = compact ? 0 : Math.Clamp(e.NewSize.Height * 0.375, 232, 330);
            Arc.LayoutTransform = compact ? new ScaleTransform(0.7, 0.7) : Transform.Identity;
            Arc.Width = e.NewSize.Width < 1000 ? 310 : 380;
            FitSky();
        };
        Header.SizeChanged += (_, _) => FitSky();
        DataContextChanged += (_, _) =>
        {
            Detach();
            if (DataContext is MainViewModel main)
            {
                Attach(main);
                SyncBody(main);
            }
            else
            {
                ClearBody();
            }
        };
        Unloaded += (_, _) =>
        {
            Detach();
            ClearBody();
        };
    }

    private void Attach(MainViewModel main)
    {
        _boundMain = main;
        _pageChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(main.CurrentPage))
            {
                SyncBody(main);
            }
        };
        main.PropertyChanged += _pageChanged;
    }

    private void Detach()
    {
        if (_boundMain is not null && _pageChanged is not null)
        {
            _boundMain.PropertyChanged -= _pageChanged;
        }

        _pageChanged = null;
        _boundMain = null;
    }

    private void SyncBody(MainViewModel main)
    {
        if (main.IsHome)
        {
            ClearBody();
            return;
        }

        if (main.IsReport)
        {
            if (_activeNonHomePage == Page.Report && ActiveBodyHost.Content is ReportView)
            {
                return;
            }

            ClearBody();
            ActiveBodyHost.Content = new ReportView();
            _activeNonHomePage = Page.Report;
            return;
        }

        if (main.IsWizard)
        {
            if (_activeNonHomePage == Page.Wizard && ActiveBodyHost.Content is WizardView)
            {
                return;
            }

            ClearBody();
            ActiveBodyHost.Content = new WizardView();
            _activeNonHomePage = Page.Wizard;
            return;
        }

        if (main.IsScrolling)
        {
            if (_pagesView is null)
            {
                _pagesView = new PagesView { Margin = new Thickness(0, 8, 0, 0) };
            }

            if (!ReferenceEquals(ActiveBodyHost.Content, _pagesView))
            {
                ActiveBodyHost.Content = _pagesView;
            }

            _activeNonHomePage = main.CurrentPage;
        }
    }

    private void ClearBody()
    {
        if (ActiveBodyHost.Content is FrameworkElement fe && !ReferenceEquals(fe, _pagesView))
        {
            fe.DataContext = null;
        }

        ActiveBodyHost.Content = null;
        _pagesView = null;
        _activeNonHomePage = null;
    }

    private void FitSky()
    {
        if (Hero.IsVisible)
        {
            _skyHeight = Header.ActualHeight;
        }

        Sky.Width = Header.ActualWidth;
        Sky.Height = Math.Max(_skyHeight, Header.ActualHeight);
        Sky.Visibility = Header.ActualWidth > 0 ? Visibility.Visible : Visibility.Hidden;
    }
}
