using System.ComponentModel;
using System.Windows;
using OpenPCManager.App.ViewModels;
using Page = OpenPCManager.App.ViewModels.Page;

namespace OpenPCManager.App.Views;

public partial class SimpleShell
{
    private const double CompactBelow = 900;
    private MainViewModel? _boundMain;
    private PropertyChangedEventHandler? _pageChanged;
    private PagesView? _pagesView;
    private Page? _activeNonHomePage;

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact), typeof(bool), typeof(SimpleShell), new PropertyMetadata(false));

    public SimpleShell()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            IsCompact = e.NewSize.Width < CompactBelow;
            Hero.Height = Math.Clamp(e.NewSize.Height * 0.44, 260, 400);
            Nav.Width = IsCompact ? 46 : 212;
            PaletteLabel.Visibility = IsCompact ? Visibility.Collapsed : Visibility.Visible;
        };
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

    /// <summary>The window is narrow, so the navigation shows icons only.</summary>
    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        private set => SetValue(IsCompactProperty, value);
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

        if (main.IsWorkbench)
        {
            if (_activeNonHomePage == Page.Cleanup && ActiveBodyHost.Content is WorkbenchView)
            {
                return;
            }

            ClearBody();
            ActiveBodyHost.Content = new WorkbenchView();
            _activeNonHomePage = Page.Cleanup;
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
            _pagesView ??= new PagesView();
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
}
