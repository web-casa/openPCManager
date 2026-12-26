using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Wpf.Ui.Appearance;

namespace OpenPCManager.App;

public partial class App : Application
{
    private SettingsStore _store = null!;
    private AppSettings _settings = null!;
    private Window? _window;
    private Page _page = Page.Home;
    private MainViewModel? _main;
    private ScanSession _scan = null!;
    private Task? _scanning;
    private Task? _opening;
    private Func<string, PlanFileResult> _openPlan = null!;
    private Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>? _executeClean;
    private OperationJournal? _journal;
    private QuarantineStore? _quarantine;

    // Development switches: --shell, --theme, --lang, --page, --size override the saved
    // settings for one run; --screenshot renders the window to a PNG and exits.
    private readonly Dictionary<string, string> _args = [];
    private (ShellMode? Shell, AppTheme Theme, string? Language) _saved;
    private (ShellMode? Shell, AppTheme Theme, string? Language) _switched;
    private bool? _appliedDark;
    private bool? _appliedHighContrast;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        foreach (var pair in e.Args.Chunk(2).Where(p => p.Length == 2))
        {
            _args[pair[0].TrimStart('-')] = pair[1];
        }

        _store = new SettingsStore(_args.GetValueOrDefault("settings") ?? SettingsStore.DefaultPath);
        _settings = _store.Load();
        _saved = (_settings.Shell, _settings.Theme, _settings.Language);
        if (_args.TryGetValue("shell", out var shell) && Enum.TryParse<ShellMode>(shell, true, out var mode)) _settings.Shell = mode;
        if (_args.TryGetValue("theme", out var theme) && Enum.TryParse<AppTheme>(theme, true, out var look)) _settings.Theme = look;
        if (_args.TryGetValue("lang", out var lang)) _settings.Language = lang;
        if (_args.TryGetValue("page", out var page) && Enum.TryParse<Page>(page, true, out var start)) _page = start;
        _settings.Sanitize();
        _switched = (_settings.Shell, _settings.Theme, _settings.Language);

        (_scan, _openPlan, _executeClean, _journal, _quarantine) = CreateScanSession(_args.GetValueOrDefault("scan-root"));
        // For screenshots of a finished scan.
        if (_args.GetValueOrDefault("open") is "scan" or "preview")
        {
            _scanning = _scan.StartAsync();
        }

        ShowCurrent();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _scan?.Cancel();
        _main?.Overlay.CancelAndWait(TimeSpan.FromSeconds(5));
        base.OnExit(e);
    }

    /// <summary>
    /// The scanner behind both interfaces. --scan-root points it at folders made for a test, so
    /// development and UI checks never read the real user folders or the real scan store.
    /// Real deletion and quarantine are constructed ONLY when --scan-root is passed.
    /// </summary>
    private static (ScanSession, Func<string, PlanFileResult>,
        Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>?,
        OperationJournal?, QuarantineStore?) CreateScanSession(string? root)
    {
        CleanScope? scope = null;
        if (root is not null)
        {
            root = Path.GetFullPath(root);
            scope = FileCleaner.CreateScope(root);
        }

        Func<string, string?> folder = root is null ? FileReader.KnownFolder : token => token.ToUpperInvariant() switch
        {
            "%LOCALAPPDATA%" => Path.Combine(root, "local"),
            "%APPDATA%" => Path.Combine(root, "roaming"),
            "%USERPROFILE%" => Path.Combine(root, "profile"),
            _ => null,
        };
        var store = new SnapshotStore(root is null ? SnapshotStore.DefaultFolder : Path.Combine(root, "scans"), TimeProvider.System, folder);
        try
        {
            // Old results go when the app starts, not only when something is scanned again.
            store.Prune();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The next scan tries again.
        }

        var user = WindowsIdentity.GetCurrent().User?.Value ?? "unknown";
        var session = new ScanSession((progress, cancel) =>
        {
            var snapshot = new Scanner(new FileReader(), folder, TimeProvider.System)
                .Scan(RuleCatalog.All, user, ScanRules.Version, cancel, progress);
            try
            {
                // So that pcctl can look at the same scan.
                store.Save(snapshot);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The window still shows the result; only pcctl cannot, and the window says so.
                return snapshot with { Unsaved = true };
            }

            return snapshot;
        });

        Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>? executeClean = null;
        OperationJournal? journal = null;
        QuarantineStore? quarantine = null;
        if (root is not null && scope is not null)
        {
            var cleaner = new FileCleaner();
            journal = cleaner.CreateOperationJournal(Path.Combine(root, "journal"), scope);
            quarantine = cleaner.CreateQuarantineStore(Path.Combine(root, "quarantine"), TimeProvider.System, scope);
            try
            {
                quarantine.PurgeExpired();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Purge retries on next startup.
            }

            var engine = new CleanupEngine(cleaner, folder, journal, quarantine, scope, TimeProvider.System);
            executeClean = (approval, progress, cancel) => engine.Execute(approval, RuleCatalog.All, cancel, progress);
        }

        return (session, path => PlanFile.Open(path, store, RuleCatalog.All, user), executeClean, journal, quarantine);
    }

    /// <summary>Builds a fresh window so language, theme and interface changes apply everywhere.</summary>
    private void ShowCurrent()
    {
        Loc.Apply(_settings.Language);
        var dark = _settings.Theme == AppTheme.Dark
            || (_settings.Theme == AppTheme.System
                && ApplicationThemeManager.GetSystemTheme() is SystemTheme.Dark or SystemTheme.CapturedMotion or SystemTheme.Glow);
        var highContrast = SystemParameters.HighContrast;
        if (_appliedDark != dark || _appliedHighContrast != highContrast)
        {
            ApplicationThemeManager.Apply(dark ? ApplicationTheme.Dark : ApplicationTheme.Light, Wpf.Ui.Controls.WindowBackdropType.None, updateAccent: false);

            ApplicationAccentColorManager.Apply(Palette.Brand(dark), dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
            Palette.Apply(Resources, dark, highContrast);
            _appliedDark = dark;
            _appliedHighContrast = highContrast;
        }
        else if (highContrast)
        {
            Palette.Apply(Resources, dark, highContrast: true);
        }
        ApplyEffects(dark);

        Window next;
        if (_settings.Shell is null)
        {
            next = new ChooseShellWindow(NewMain, choice =>
            {
                _settings.Shell = choice;
                Rebuild();
            });
        }
        else
        {
            _main?.Detach();
            _main = NewMain(_settings, _page);
            next = new MainWindow { DataContext = _main };
        }

        if (_args.TryGetValue("size", out var size) && size.Split('x') is [var w, var h])
        {
            (next.Width, next.Height) = (double.Parse(w), double.Parse(h));
        }

        // Small or strongly scaled screens: never open larger than the desktop.
        var area = SystemParameters.WorkArea.Size;
        if (_args.TryGetValue("workarea", out var pretend) && pretend.Split('x') is [var areaWidth, var areaHeight])
        {
            area = new Size(double.Parse(areaWidth), double.Parse(areaHeight));
        }

        var (fitted, floor) = WindowFit.Fit(new Size(next.Width, next.Height), new Size(next.MinWidth, next.MinHeight), area);
        (next.MinWidth, next.MinHeight) = (floor.Width, floor.Height);
        (next.Width, next.Height) = (fitted.Width, fitted.Height);

        if (_window is { IsLoaded: true } old)
        {
            next.WindowStartupLocation = WindowStartupLocation.Manual;
            next.Left = WindowFit.Position(old.Left + (old.ActualWidth - next.Width) / 2, next.Width,
                SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenWidth);
            next.Top = WindowFit.Position(old.Top + (old.ActualHeight - next.Height) / 2, next.Height,
                SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenHeight);
        }

        // Screenshot helpers for pages that only appear after an action.
        if (_main is not null && _args.TryGetValue("open", out var open))
        {
            if (open == "palette")
            {
                _main.Palette.OpenCommand.Execute(null);
                _main.Palette.Query = _args.GetValueOrDefault("query", "");
            }
            else if (open == "result")
            {
                _main.Overlay.PreviewResult(Planner.Build(SampleCatalog.Candidates));
            }
            else if (open == "confirm")
            {
                _main.Overlay.Request(Planner.Build(SampleCatalog.Candidates));
            }
        }

        // --plan opens a pcctl plan file once, as the button on the plans page does.
        if (_main is not null && _args.Remove("plan", out var planFile))
        {
            _main.NavigateCommand.Execute(Page.Plans);
            _opening = _main.Plans.OpenFileAsync(planFile);
        }

        if (_main is not null && _args.TryGetValue("step", out var step))
        {
            _main.Wizard.Step = int.Parse(step);
        }

        // Screenshots render off screen, so taking a batch does not interrupt whoever is at the PC.
        if (_args.ContainsKey("screenshot"))
        {
            next.WindowStartupLocation = WindowStartupLocation.Manual;
            (next.Left, next.Top) = (-32000, -32000);
            (next.ShowActivated, next.ShowInTaskbar) = (false, false);
        }

        var previous = _window;
        _window = next;
        next.Show();
        previous?.Close();

        if (_args.TryGetValue("screenshot", out var target))
        {
            next.ContentRendered += async (_, _) =>
            {
                if (_opening is not null)
                {
                    await _opening;
                }

                if (_scanning is not null)
                {
                    await _scanning;
                    if (_args.GetValueOrDefault("open") == "preview")
                    {
                        _main?.Workbench.PreviewCommand.Execute(null);
                    }
                }

                _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                {
                    SaveScreenshot(next, target);
                    Shutdown();
                });
            };
        }
    }

    private MainViewModel NewMain(AppSettings settings, Page page) =>
        new(HealthSnapshot.Sample, settings, Rebuild, page, new SecurityReader(), new SystemMeter(), _scan, _openPlan, _executeClean, _journal, _quarantine);

    private void ApplyEffects(bool dark)
    {
        var effects = _settings.Effects && !_args.ContainsKey("screenshot");
        Motion.Enabled = effects && SystemParameters.ClientAreaAnimation;

        // Frosted glass needs a see-through dialog, so Windows' transparency and contrast settings turn it off.
        var transparency = Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1);
        Glass.Enabled = _settings.Effects && !SystemParameters.HighContrast && transparency is not 0;
        Resources["GlassTintOpacity"] = Glass.Enabled ? (dark ? 0.9 : 0.92) : 1.0;
        var scrim = new SolidColorBrush(Color.FromArgb(Glass.Enabled ? (byte)0x38 : (byte)0x80, 0, 0, 0));
        scrim.Freeze();
        Resources["ScrimBrush"] = scrim;
    }

    private void Rebuild()
    {
        _page = _main?.CurrentPage ?? _page;
        if (!_args.ContainsKey("screenshot") && !_store.Save(SettingsToSave()))
        {
            MessageBox.Show(Loc.Get("Error_SaveSettings"), Loc.Get("AppName"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // Deferred: this is usually called from a control inside the window being replaced.
        Dispatcher.BeginInvoke(ShowCurrent);
    }

    // Command-line switches apply to one run: keep the saved value unless the user changed it.
    private AppSettings SettingsToSave() => new()
    {
        Shell = _settings.Shell == _switched.Shell ? _saved.Shell ?? _settings.Shell : _settings.Shell,
        Theme = _settings.Theme == _switched.Theme ? _saved.Theme : _settings.Theme,
        Language = _settings.Language == _switched.Language ? _saved.Language : _settings.Language,
        LargeText = _settings.LargeText,
        Effects = _settings.Effects,
    };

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
