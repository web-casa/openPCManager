using System.Windows;
using System.Windows.Media;

namespace OpenPCManager.App.Views;

public partial class ClassicShell
{
    // Tall enough for the tabs and the result together. On other pages the header simply shows less of
    // the same sky, so moving between pages never swaps the picture.
    private double _skyHeight = 430;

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
