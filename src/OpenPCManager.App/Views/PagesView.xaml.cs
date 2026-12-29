using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using OpenPCManager.App.ViewModels;
using Page = OpenPCManager.App.ViewModels.Page;

namespace OpenPCManager.App.Views;

public partial class PagesView
{
    private MainViewModel? _boundMain;
    private PropertyChangedEventHandler? _pageChanged;
    private Page? _renderedPage;

    public PagesView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            Detach();
            if (DataContext is MainViewModel main)
            {
                _boundMain = main;
                _pageChanged = (_, e) =>
                {
                    if (e.PropertyName == nameof(main.CurrentPage))
                    {
                        SyncPage(main);
                        ScrollToTop();
                    }
                };
                main.PropertyChanged += _pageChanged;
                SyncPage(main);
            }
            else
            {
                ReleaseHost();
            }
        };
        Loaded += (_, _) =>
        {
            if (DataContext is MainViewModel main)
            {
                if (_boundMain is null)
                {
                    _boundMain = main;
                    _pageChanged = (_, e) =>
                    {
                        if (e.PropertyName == nameof(main.CurrentPage))
                        {
                            SyncPage(main);
                            ScrollToTop();
                        }
                    };
                    main.PropertyChanged += _pageChanged;
                }

                SyncPage(main);
            }
        };
        Unloaded += (_, _) =>
        {
            Detach();
            ReleaseHost();
        };
    }

    private void SyncPage(MainViewModel main)
    {
        var page = main.CurrentPage;
        if (!main.IsScrolling)
        {
            ReleaseHost();
            return;
        }

        if (_renderedPage == page && PageHost.Content is not null)
        {
            return;
        }

        var previous = _renderedPage;
        ReleaseHost();
        PageHost.Content = CreatePageView(main, page);
        _renderedPage = page;

        if (previous is Page.Space or Page.Hardware or Page.Network or Page.Toolbox or Page.Settings or Page.Security)
        {
            MemoryTrimmer.TrimLight();
        }
    }

    private object? CreatePageView(MainViewModel main, Page page) => page switch
    {
        Page.Security => new CockpitView(),
        Page.CleanupHub => new CleanupHubView(),
        Page.SystemClean => new SystemCleanView(),
        Page.TidyTools => new TidyView(),
        Page.Network => new NetworkView(),
        Page.Hardware => new HardwareView(),
        Page.More => new MoreView(),
        Page.Popups => new PopupsView(),
        Page.ContextMenu => new ContextMenuView(),
        Page.Services => new ServicesView(),
        Page.Toolbox => new ToolboxView(),
        Page.Diagnostics => new DiagnosticsView(),
        Page.DevEnv => new DevEnvView(),
        Page.Space => new SpaceView(),
        Page.Plans => new PlansView(),
        Page.Settings => new SettingsView(),
        Page.Boost => CreateTemplateHost(main, "Page_Boost"),
        Page.Startup => CreateTemplateHost(main, "Page_Startup"),
        Page.Uninstall => CreateTemplateHost(main, "Page_Uninstall"),
        Page.Leftovers => CreateTemplateHost(main, "Page_Leftovers"),
        Page.History => CreateTemplateHost(main, "Page_History"),
        _ => null,
    };

    private ContentControl CreateTemplateHost(MainViewModel main, string key) => new()
    {
        Content = main,
        ContentTemplate = (DataTemplate)Resources[key],
        Focusable = false,
    };

    private void ReleaseHost()
    {
        if (PageHost.Content is FrameworkElement fe)
        {
            fe.DataContext = null;
        }

        PageHost.Content = null;
        _renderedPage = null;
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
}
