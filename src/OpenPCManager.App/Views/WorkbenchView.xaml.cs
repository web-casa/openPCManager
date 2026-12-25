using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenPCManager.App.ViewModels;

namespace OpenPCManager.App.Views;

public partial class WorkbenchView
{
    private const double SideBySideFrom = 780;

    public WorkbenchView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
    }

    private void Arrange(double width)
    {
        var beside = width >= SideBySideFrom;
        // Long button labels wrap below each other before they squeeze the text beside them.
        Actions.MaxWidth = Math.Max(220, width - (beside ? 300 : 0) - 290);
        ScanNote.Visibility = beside ? Visibility.Visible : Visibility.Collapsed;
        SideColumn.Width = new GridLength(beside ? 300 : 0);
        BottomRow.Height = new GridLength(beside ? 0 : 180);
        Grid.SetColumn(Details, beside ? 1 : 0);
        Grid.SetRow(Details, beside ? 0 : 1);
        Details.Margin = beside ? new Thickness(0, 18, 20, 16) : new Thickness(36, 0, 20, 16);
    }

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
