using System.Windows.Input;
using System.Windows.Threading;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App.Views;

public partial class PaletteView
{
    public PaletteView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Keyboard.Focus(Query));
            }
        };
    }

    private PaletteViewModel Palette => ((MainViewModel)DataContext).Palette;

    private void Navigate(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: Palette.Move(1); break;
            case Key.Up: Palette.Move(-1); break;
            case Key.Enter: Palette.RunCommand.Execute(null); break;
            default: return;
        }

        Results.ScrollIntoView(Results.SelectedItem);
        e.Handled = true;
    }

    private void CloseOnBackdrop(object sender, MouseButtonEventArgs e)
    {
        if (!Box.IsMouseOver)
        {
            Palette.CloseCommand.Execute(null);
        }
    }
}
