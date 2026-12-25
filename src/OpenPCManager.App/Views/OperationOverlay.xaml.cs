using System.Windows.Input;
using System.Windows.Threading;

namespace OpenPCManager.App.Views;

public partial class OperationOverlay
{
    public OperationOverlay()
    {
        InitializeComponent();
        // Focus starts on the harmless button, so a stray Enter never confirms.
        IsVisibleChanged += (_, _) => FocusSafeButton();
        CloseButton.IsVisibleChanged += (_, _) => FocusSafeButton();
    }

    private void FocusSafeButton() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
    {
        var button = CloseButton.IsVisible ? CloseButton : CancelButton;
        if (button.IsVisible)
        {
            Keyboard.Focus(button);
        }
    });
}
