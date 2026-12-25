using System.Windows;
using PcCare.Core;

namespace PcCare.App;

public partial class ChooseShellWindow
{
    private readonly Action<ShellMode> _choose;

    public ChooseShellWindow(Action<ShellMode> choose)
    {
        _choose = choose;
        InitializeComponent();
    }

    private void ChooseSimple(object sender, RoutedEventArgs e) => _choose(ShellMode.Simple);

    private void ChooseClassic(object sender, RoutedEventArgs e) => _choose(ShellMode.Classic);
}
