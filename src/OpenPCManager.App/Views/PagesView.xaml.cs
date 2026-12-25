namespace OpenPCManager.App.Views;

public partial class PagesView
{
    public PagesView()
    {
        InitializeComponent();
        // Every page starts at its top, not where the previous one was left.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ViewModels.MainViewModel main)
            {
                main.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(main.CurrentPage))
                    {
                        ScrollToTop();
                    }
                };
            }
        };
    }
}
