using System.Windows;

namespace OpenPCManager.App.Views;

public partial class SimpleShell
{
    private const double CompactBelow = 900;

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact), typeof(bool), typeof(SimpleShell), new PropertyMetadata(false));

    public SimpleShell()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            IsCompact = e.NewSize.Width < CompactBelow;
            Hero.Height = Math.Clamp(e.NewSize.Height * 0.44, 260, 400);
            Nav.Width = IsCompact ? 46 : 212;
            PaletteLabel.Visibility = IsCompact ? Visibility.Collapsed : Visibility.Visible;
        };
    }

    /// <summary>The window is narrow, so the navigation shows icons only.</summary>
    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        private set => SetValue(IsCompactProperty, value);
    }
}
