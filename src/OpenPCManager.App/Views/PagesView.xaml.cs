using System.ComponentModel;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App.Views;

public partial class PagesView
{
    private MainViewModel? _boundMain;
    private PropertyChangedEventHandler? _pageChanged;

    public PagesView()
    {
        InitializeComponent();
        // Every page starts at its top, not where the previous one was left.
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
                        ScrollToTop();
                    }
                };
                main.PropertyChanged += _pageChanged;
            }
        };
        Unloaded += (_, _) => Detach();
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
