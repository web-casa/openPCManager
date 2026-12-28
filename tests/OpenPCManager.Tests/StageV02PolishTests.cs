using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.App.Views;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class StageV02PolishTests
{
    private static string ExpandTestEnv(string input) =>
        input.Replace("%SystemRoot%", @"C:\Windows", StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe,0", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", 0)]
    [InlineData(@"""C:\Program Files\App\app.exe"",2", @"C:\Program Files\App\app.exe", 2)]
    [InlineData(@"""C:\Program Files\App\app.exe,3""", @"C:\Program Files\App\app.exe", 3)]
    [InlineData(@"%SystemRoot%\System32\shell32.dll,-154", @"C:\Windows\System32\shell32.dll", -154)]
    [InlineData(@"C:\Tools\Comma,App\tool.ico", @"C:\Tools\Comma,App\tool.ico", 0)]
    [InlineData(@"C:\Tools\App\ARPIcon", @"C:\Tools\App\ARPIcon", 0)]
    public void TryParseIconLocation_AcceptsValidFormats(string raw, string expectedPath, int expectedIndex)
    {
        var ok = UninstallPolicy.TryParseIconLocation(raw, ExpandTestEnv, out var path, out var index);

        Assert.True(ok);
        Assert.Equal(expectedPath, path);
        Assert.Equal(expectedIndex, index);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"\\server\share\app.ico")]
    [InlineData("//server/share/app.ico")]
    [InlineData(@"\\?\C:\Tools\app.ico")]
    [InlineData(@"relative\app.ico")]
    [InlineData(@"%UNKNOWN_VAR%\app.ico")]
    [InlineData("C:\\Tools\\app.ico\n,0")]
    [InlineData(@"""C:\Tools\app.exe"" garbage")]
    public void TryParseIconLocation_RejectsUnsafeOrInvalidInputs(string? raw)
    {
        var ok = UninstallPolicy.TryParseIconLocation(raw, ExpandTestEnv, out _, out _);
        Assert.False(ok);
    }

    [Theory]
    [InlineData("{8078A005-EBA5-4E1A-9AAF-EC4693A1D7C3}", "500A87085ABEA1E4A9FACE64391A7D3C")]
    [InlineData("48AB8A7B-6381-4B15-AC25-2FAFF9056C1A", "B7A8BA84183651B4CA52F2FA9F50C6A1")]
    [InlineData("{E7C94A50-3773-4A15-B082-8A30BDE0E10F}", "05A49C7E377351A40B28A803DB0E1EF0")]
    public void TryCompressMsiProductCode_MatchesWindowsInstallerFormat(string input, string expected)
    {
        Assert.True(UninstallPolicy.TryCompressMsiProductCode(input, out var compressed));
        Assert.Equal(expected, compressed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    public void TryCompressMsiProductCode_RejectsInvalidGuid(string? input)
    {
        Assert.False(UninstallPolicy.TryCompressMsiProductCode(input, out _));
    }

    [Fact]
    public void TryResolveStoreLogoPath_PrefersUnplatedOverContrastAndBlocksTraversal()
    {
        var root = Path.Combine(Path.GetTempPath(), "opcm-store-logo-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pkgRoot = Path.Combine(root, "Vendor.App_1.0.0.0_x64__abc");
            var assets = Path.Combine(pkgRoot, "Assets");
            Directory.CreateDirectory(assets);
            File.WriteAllBytes(Path.Combine(assets, "AppList.targetsize-48_contrast-black.png"), [1, 2, 3]);
            var preferred = Path.Combine(assets, "AppList.targetsize-48_altform-unplated.png");
            File.WriteAllBytes(preferred, [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(assets, "AppList.scale-100.png"), [1, 2, 3]);

            var outside = Path.Combine(root, "outside.png");
            File.WriteAllBytes(outside, [1, 2, 3]);

            Assert.Null(InstalledAppManager.TryResolveStoreLogoPath(pkgRoot, root, @"..\outside.png"));

            var resolved = InstalledAppManager.TryResolveStoreLogoPath(pkgRoot, root, @"Assets\AppList.png");
            Assert.Equal(preferred, resolved);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void AppIconLoader_LoadsIcoPngAndPe_AndRejectsMissingUncAndJunction()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "opcm-icons-" + Guid.NewGuid().ToString("N"));
        var targetDir = Path.Combine(tempDir, "real");
        var junctionDir = Path.Combine(tempDir, "link");
        try
        {
            Directory.CreateDirectory(targetDir);
            AppIconLoader.ClearCache();

            // Valid PNG
            var pngPath = Path.Combine(targetDir, "sample.png");
            var bmp = BitmapSource.Create(
                48, 48, 96, 96, PixelFormats.Bgra32, null, new byte[48 * 48 * 4], 48 * 4);
            bmp.Freeze();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(pngPath))
            {
                encoder.Save(fs);
            }

            var loadedPng = AppIconLoader.Load(pngPath);
            Assert.NotNull(loadedPng);
            Assert.True(loadedPng.IsFrozen);

            // Valid ICO from repo assets
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var icoSrc = Path.Combine(repoRoot, "src", "OpenPCManager.App", "Assets", "AppIcon.ico");
            if (File.Exists(icoSrc))
            {
                var icoCopy = Path.Combine(targetDir, "app.ico");
                File.Copy(icoSrc, icoCopy);
                var loadedIco = AppIconLoader.Load(icoCopy);
                Assert.NotNull(loadedIco);
                Assert.True(loadedIco.IsFrozen);
            }

            // Valid PE executable icon
            var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Assert.True(File.Exists(explorerPath));
            var loadedExe = AppIconLoader.Load($"{explorerPath},0");
            Assert.NotNull(loadedExe);
            Assert.True(loadedExe.IsFrozen);

            // Reject missing and UNC
            Assert.Null(AppIconLoader.Load(Path.Combine(targetDir, "missing.ico")));
            Assert.Null(AppIconLoader.Load(@"\\invalid-host\share\app.ico"));

            // Reject directory junction (reparse point, creatable non-elevated on Windows)
            using (var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionDir}\" \"{targetDir}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            }))
            {
                Assert.NotNull(proc);
                proc.WaitForExit(5000);
                Assert.Equal(0, proc.ExitCode);
            }

            Assert.Null(AppIconLoader.Load(Path.Combine(junctionDir, "sample.png")));
        }
        finally
        {
            if (Directory.Exists(junctionDir))
            {
                Directory.Delete(junctionDir);
            }

            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void AppRow_And_UninstallViewModel_ExposeIconFallbackAndReuseIconOnFilter()
    {
        var fakeIcon = BitmapSource.Create(
            16, 16, 96, 96, PixelFormats.Bgra32, null, new byte[16 * 16 * 4], 16 * 4);
        fakeIcon.Freeze();

        var withIcon = new InstalledSoftware(
            UninstallPolicy.MakeId(AppRegistryScope.CurrentUser, "WithIcon"),
            "Edge Browser", "Microsoft", "1.0", AppInstallKind.Desktop, AppRegistryScope.CurrentUser,
            1024, null, null, @"C:\Edge\uninstall.exe", null, false, IconLocation: @"C:\Edge\msedge.exe,0");
        var withoutIcon = new InstalledSoftware(
            UninstallPolicy.MakeId(AppRegistryScope.CurrentUser, "NoIcon"),
            "Plain Tool", "Vendor", "1.0", AppInstallKind.Desktop, AppRegistryScope.CurrentUser,
            512, null, null, @"C:\Plain\uninstall.exe", null, false, IconLocation: null);

        var loadCalls = 0;
        var vm = new UninstallViewModel(
            new OverlayViewModel(),
            isElevated: false,
            reader: new StaticAppReader([withIcon, withoutIcon]),
            executeUninstall: (_, _) => new UninstallResult(withIcon.Id, withIcon.Name, UninstallStatus.Launched),
            loadIcon: loc =>
            {
                loadCalls++;
                return loc is null ? null : fakeIcon;
            });

        Assert.Equal(2, loadCalls);
        var edgeRow = Assert.Single(vm.Shown, r => r.Name == "Edge Browser");
        Assert.True(edgeRow.HasIconImage);
        Assert.False(edgeRow.ShowInitialFallback);
        Assert.Same(fakeIcon, edgeRow.IconImage);

        var plainRow = Assert.Single(vm.Shown, r => r.Name == "Plain Tool");
        Assert.False(plainRow.HasIconImage);
        Assert.True(plainRow.ShowInitialFallback);
        Assert.Null(plainRow.IconImage);

        // Filtering must produce new AppRow instances while reusing already loaded icons.
        vm.Search = "Edge";
        var filteredRow = Assert.Single(vm.Shown);
        Assert.NotSame(edgeRow, filteredRow);
        Assert.Same(fakeIcon, filteredRow.IconImage);
        Assert.Equal(2, loadCalls);
    }

    [Fact]
    public void Motion_Freezables_AreFrozen()
    {
        Assert.True(Motion.Decelerate.IsFrozen);
        var tween = Motion.Tween(0, 1, Motion.Quick);
        Assert.True(tween.IsFrozen);
    }

    [Fact]
    public void ShellSwitches_And_ChooseShellWindow_ReleaseClosedTreesAndThemeHandlers()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                EnsureWpfApplication();
                var baselineHandlers = GetThemeChangedSubscriberCount();
                var weakWindows = new List<WeakReference>();
                var weakViewModels = new List<WeakReference>();
                var weakShells = new List<WeakReference>();

                var scan = new ScanSession((_, _) => new ScanSnapshot(
                    Guid.NewGuid(), DateTimeOffset.UtcNow, "test", "v1", ScanStatus.Complete, [], []));

                for (var i = 0; i < 20; i++)
                {
                    var mode = i % 2 == 0 ? ShellMode.Simple : ShellMode.Classic;
                    var (wrWin, wrVm, wrShell) = OpenAndCloseMainWindow(mode, scan);
                    weakWindows.Add(wrWin);
                    weakViewModels.Add(wrVm);
                    weakShells.Add(wrShell);
                }

                var wrChoose = OpenAndCloseChooseShellWindow(scan);
                weakWindows.Add(wrChoose);

                PumpDispatcherIdle();
                ForceFullGc();

                var aliveWindows = weakWindows.Count(w => w.IsAlive);
                var aliveVms = weakViewModels.Count(w => w.IsAlive);
                var aliveShells = weakShells.Count(w => w.IsAlive);
                var afterHandlers = GetThemeChangedSubscriberCount();

                Assert.Equal(0, aliveWindows);
                Assert.Equal(0, aliveVms);
                Assert.Equal(0, aliveShells);
                Assert.Equal(baselineHandlers, afterHandlers);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "STA memory leak regression test timed out.");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException($"STA shell leak test failed: {failure}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Window, WeakReference ViewModel, WeakReference Shell) OpenAndCloseMainWindow(
        ShellMode mode, ScanSession scan)
    {
        var vm = NewTestMainViewModel(mode, scan);
        var window = new MainWindow
        {
            DataContext = vm,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowActivated = false,
            ShowInTaskbar = false,
            Width = 960,
            Height = 640,
        };
        window.Show();
        PumpDispatcherIdle();

        var shell = window.ShellHost.Children.Cast<UIElement>().SingleOrDefault();
        Assert.NotNull(shell);
        if (mode == ShellMode.Simple)
        {
            Assert.IsType<SimpleShell>(shell);
        }
        else
        {
            Assert.IsType<ClassicShell>(shell);
        }

        var wrWin = new WeakReference(window);
        var wrVm = new WeakReference(vm);
        var wrShell = new WeakReference(shell);

        vm.Detach();
        window.Close();
        PumpDispatcherIdle();

        return (wrWin, wrVm, wrShell);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndCloseChooseShellWindow(ScanSession scan)
    {
        var window = new ChooseShellWindow((settings, _) => NewTestMainViewModel(settings.Shell ?? ShellMode.Simple, scan), _ => { })
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowActivated = false,
            ShowInTaskbar = false,
        };
        window.Show();
        PumpDispatcherIdle();
        var wr = new WeakReference(window);
        window.Close();
        PumpDispatcherIdle();
        return wr;
    }

    private static MainViewModel NewTestMainViewModel(ShellMode mode, ScanSession scan) =>
        new(
            HealthSnapshot.Sample,
            new AppSettings { Shell = mode, Effects = false },
            () => { },
            Page.Home,
            new StubSecurityReader(),
            new StubSystemMeter(),
            scan);

    private static void EnsureWpfApplication()
    {
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        if (Application.Current is not null)
        {
            return;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Light });
        app.Resources.MergedDictionaries.Add(new ControlsDictionary());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/openPCManager;component/Styles.xaml", UriKind.Absolute),
        });
        Palette.Apply(app.Resources, dark: false, highContrast: false);
        app.Resources["GlassTintOpacity"] = 1.0;
        var scrim = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0));
        scrim.Freeze();
        app.Resources["ScrimBrush"] = scrim;
        Loc.Apply("en");
    }

    private static void PumpDispatcherIdle()
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void ForceFullGc()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }
    }

    private static int GetThemeChangedSubscriberCount()
    {
        var field = typeof(ApplicationThemeManager).GetField("Changed", BindingFlags.Static | BindingFlags.NonPublic);
        var del = field?.GetValue(null) as Delegate;
        return del?.GetInvocationList().Length ?? 0;
    }

    private sealed class StaticAppReader(IReadOnlyList<InstalledSoftware> apps) : IInstalledAppReader
    {
        public IReadOnlyList<InstalledSoftware> ListAll() => apps;
    }

    private sealed class StubSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class StubSystemMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(10, 4L * 1024 * 1024 * 1024, 16L * 1024 * 1024 * 1024, 50L * 1024 * 1024 * 1024, 200L * 1024 * 1024 * 1024, 0, 0);
    }
}
