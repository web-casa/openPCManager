using System.Windows.Input;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App.Views;

public partial class WorkbenchView
{
    public WorkbenchView() => InitializeComponent();

    // Keyboard users tick the highlighted row without tabbing into it.
    private void ToggleWithSpace(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && List.SelectedItem is CandidateRow { CanSelect: true } row)
        {
            row.IsSelected = !row.IsSelected;
            e.Handled = true;
        }
    }
}
