using System.Windows.Input;
using System.Windows.Media;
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
        CancelRunButton.IsVisibleChanged += (_, _) => FocusSafeButton();
    }

    /// <summary>The classic interface's larger text applies to the dialog too.</summary>
    public void SetScale(double factor) => Dialog.LayoutTransform = new ScaleTransform(factor, factor);

    private void FocusSafeButton() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
    {
        var button = CancelRunButton.IsVisible ? CancelRunButton
            : CloseButton.IsVisible ? CloseButton
            : CancelButton;
        if (button.IsVisible)
        {
            Keyboard.Focus(button);
        }
    });
}
