using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenPCManager.App.ViewModels;
using OpenPCManager.App.Views;
using OpenPCManager.Core;
using Page = OpenPCManager.App.ViewModels.Page;

namespace OpenPCManager.App;

public partial class ChooseShellWindow
{
    private static readonly Size PreviewSize = new(1120, 720);

    private readonly Action<ShellMode> _choose;

    public ChooseShellWindow(Func<AppSettings, Page, MainViewModel> build, Action<ShellMode> choose)
    {
        _choose = choose;
        InitializeComponent();
        Show(SimplePreview, new SimpleShell(), build(new AppSettings { Shell = ShellMode.Simple }, Page.Home));
        Show(ClassicPreview, new ClassicShell(), build(new AppSettings { Shell = ShellMode.Classic }, Page.Home));
        Closed += (_, _) =>
        {
            SimplePreview.Background = null;
            ClassicPreview.Background = null;
        };
    }

    // Draws the real interface into a picture: it can never go out of date, and it adds no
    // controls that the keyboard or a screen reader could wander into.
    private static void Show(Border target, UserControl shell, MainViewModel main)
    {
        const double scale = 0.8;
        var frame = new Border
        {
            DataContext = main,
            Child = shell,
            Background = (Brush)Application.Current.Resources["GroundBrush"],
        };
        System.Windows.Documents.TextElement.SetFontFamily(frame, (FontFamily)Application.Current.Resources["UiFont"]);
        System.Windows.Documents.TextElement.SetForeground(frame, (Brush)Application.Current.Resources["InkBrush"]);

        var motion = Motion.Enabled;
        Motion.Enabled = false;
        for (var pass = 0; pass < 2; pass++)
        {
            // Twice, because the first pass tells the shell how wide it is.
            frame.InvalidateMeasure();
            frame.Measure(PreviewSize);
            frame.Arrange(new Rect(PreviewSize));
            frame.UpdateLayout();
        }

        var picture = new RenderTargetBitmap(
            (int)(PreviewSize.Width * scale), (int)(PreviewSize.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(frame);
        picture.Freeze();
        Motion.Enabled = motion;

        // Only a picture is kept: the model behind it must not go on following the scan.
        main.Detach();
        TitleBarCleanup.DetachUnloaded(shell);
        frame.Child = null;
        frame.DataContext = null;
        var brush = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        brush.Freeze();
        target.Background = brush;
        target.SizeChanged += (_, e) => target.Height = e.NewSize.Width * PreviewSize.Height / PreviewSize.Width;
    }

    private void ChooseSimple(object sender, RoutedEventArgs e) => _choose(ShellMode.Simple);

    private void ChooseClassic(object sender, RoutedEventArgs e) => _choose(ShellMode.Classic);
}