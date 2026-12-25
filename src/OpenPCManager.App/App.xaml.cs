using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using Wpf.Ui.Appearance;

namespace OpenPCManager.App;

public partial class App : Application
{
    private SettingsStore _store = null!;
    private AppSettings _settings = null!;
    private Window? _window;
    private Page _page = Page.Home;
    private MainViewModel? _main;

    // Development switches: --shell, --theme, --lang, --page, --size override the saved
    // settings for one run; --screenshot renders the window to a PNG and exits.
    private Dictionary<string, string> _args = [];

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _args = e.Args.Chunk(2).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].TrimStart('-'), p => p[1]);

        _store = new SettingsStore(_args.GetValueOrDefault("settings") ?? SettingsStore.DefaultPath);
        _settings = _store.Load();
        if (_args.TryGetValue("shell", out var shell)) _settings.Shell = Enum.Parse<ShellMode>(shell, true);
        if (_args.TryGetValue("theme", out var theme)) _settings.Theme = Enum.Parse<AppTheme>(theme, true);
        if (_args.TryGetValue("lang", out var lang)) _settings.Language = lang;
        if (_args.TryGetValue("page", out var page)) _page = Enum.Parse<Page>(page, true);

        ShowCurrent();
    }

    /// <summary>Builds a fresh window so language, theme and interface changes apply everywhere.</summary>
    private void ShowCurrent()
    {
        Loc.Apply(_settings.Language);
        var dark = _settings.Theme == AppTheme.Dark
            || (_settings.Theme == AppTheme.System
                && ApplicationThemeManager.GetSystemTheme() is SystemTheme.Dark or SystemTheme.CapturedMotion or SystemTheme.Glow);
        ApplicationThemeManager.Apply(dark ? ApplicationTheme.Dark : ApplicationTheme.Light, Wpf.Ui.Controls.WindowBackdropType.None, updateAccent: false);

        ApplyEffects(dark);

        Window next;
        if (_settings.Shell is null)
        {
            next = new ChooseShellWindow(choice =>
            {
                _settings.Shell = choice;
                Rebuild();
            });
        }
        else
        {
            _main = new MainViewModel(HealthSnapshot.Sample, _settings, Rebuild, _page);
            next = new MainWindow { DataContext = _main };
        }

        if (_window is { IsLoaded: true } old)
        {
            next.WindowStartupLocation = WindowStartupLocation.Manual;
            next.Left = old.Left + (old.ActualWidth - next.Width) / 2;
            next.Top = old.Top + (old.ActualHeight - next.Height) / 2;
        }

        if (_args.TryGetValue("size", out var size) && size.Split('x') is [var w, var h])
        {
            (next.Width, next.Height) = (double.Parse(w), double.Parse(h));
        }

        // Screenshot helpers for pages that only appear after an action.
        if (_main is not null && _args.TryGetValue("open", out var open))
        {
            if (open == "palette")
            {
                _main.Palette.OpenCommand.Execute(null);
                _main.Palette.Query = _args.GetValueOrDefault("query", "");
            }
            else
            {
                _main.Workbench.PreviewCommand.Execute(null);
                if (open == "result") _main.Overlay.ConfirmCommand.Execute(null);
            }
        }

        if (_main is not null && _args.TryGetValue("step", out var step))
        {
            _main.Wizard.Step = int.Parse(step);
        }

        var previous = _window;
        _window = next;
        next.Show();
        previous?.Close();

        if (_args.TryGetValue("screenshot", out var target))
        {
            next.ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                SaveScreenshot(next, target);
                Shutdown();
            });
        }
    }

    private void ApplyEffects(bool dark)
    {
        var effects = _settings.Effects && !_args.ContainsKey("screenshot");
        Motion.Enabled = effects && SystemParameters.ClientAreaAnimation;

        // Frosted glass needs a see-through dialog, so Windows' transparency and contrast settings turn it off.
        var transparency = Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1);
        Glass.Enabled = _settings.Effects && !SystemParameters.HighContrast && transparency is not 0;
        Resources["GlassTintOpacity"] = Glass.Enabled ? (dark ? 0.78 : 0.82) : 1.0;
        Resources["ScrimBrush"] = new SolidColorBrush(Color.FromArgb(Glass.Enabled ? (byte)0x38 : (byte)0x80, 0, 0, 0));
    }

    private void Rebuild()
    {
        _page = _main?.CurrentPage ?? _page;
        if (!_args.ContainsKey("screenshot") && !_store.Save(_settings))
        {
            MessageBox.Show(Loc.Get("Error_SaveSettings"), Loc.Get("AppName"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // Deferred: this is usually called from a control inside the window being replaced.
        Dispatcher.BeginInvoke(ShowCurrent);
    }

    private static void SaveScreenshot(Window window, string path)
    {
        var root = (FrameworkElement)window.Content;
        const double scale = 1.0;
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }

        bitmap.Render(background);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
