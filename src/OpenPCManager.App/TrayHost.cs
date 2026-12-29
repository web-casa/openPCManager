using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Interop;
using OpenPCManager.App.ViewModels;
using Page = OpenPCManager.App.ViewModels.Page;

namespace OpenPCManager.App;

/// <summary>
/// Zero-dependency Win32 <c>Shell_NotifyIconW</c> tray icon host. Uses a hidden top-level
/// message window so <c>TaskbarCreated</c> broadcasts re-register the icon after Explorer restarts.
/// </summary>
public sealed class TrayHost : IDisposable
{
    private const int WmCallback = 0x8000 + 0x101;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;
    private const int NinBalloonUserClick = 0x0405;
    private const uint IdiApplication = 32512;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr Hwnd;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string InfoTitle;
        public uint InfoFlags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly Action _onToggleFlyout;
    private readonly Action _onShowMain;
    private readonly Action<Page> _onOpenPage;
    private readonly Action _onExit;
    private readonly Func<bool>? _isMonitorVisible;
    private readonly Action? _onToggleMonitor;
    private readonly Action? _onOpenBootTrend;
    private readonly Action? _onBalloonClicked;
    private readonly uint _taskbarCreatedMsg;
    private readonly HwndSource _source;
    private readonly IntPtr _icon;
    private readonly bool _ownsIcon;
    private string _tooltip;
    private bool _added;
    private bool _disposed;
    private ContextMenu? _menu;

    public TrayHost(
        string tooltip,
        Action onToggleFlyout,
        Action onShowMain,
        Action<Page> onOpenPage,
        Action onExit,
        Func<bool>? isMonitorVisible = null,
        Action? onToggleMonitor = null,
        Action? onOpenBootTrend = null,
        Action? onBalloonClicked = null)
    {
        _tooltip = TrimTip(tooltip);
        _onToggleFlyout = onToggleFlyout;
        _onShowMain = onShowMain;
        _onOpenPage = onOpenPage;
        _onExit = onExit;
        _isMonitorVisible = isMonitorVisible;
        _onToggleMonitor = onToggleMonitor;
        _onOpenBootTrend = onOpenBootTrend;
        _onBalloonClicked = onBalloonClicked;
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

        var parameters = new HwndSourceParameters("openPCManagerTraySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = 0,
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);

        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe) && ExtractIconExW(exe, 0, IntPtr.Zero, out var smallIcon, 1) > 0 && smallIcon != IntPtr.Zero)
        {
            _icon = smallIcon;
            _ownsIcon = true;
        }
        else
        {
            _icon = LoadIconW(IntPtr.Zero, new IntPtr(IdiApplication));
            _ownsIcon = false;
        }

        AddIcon();
    }

    public void UpdateTooltip(string tooltip)
    {
        if (_disposed)
        {
            return;
        }

        _tooltip = TrimTip(tooltip);
        if (_added)
        {
            var data = BuildData();
            Shell_NotifyIconW(NimModify, ref data);
        }
    }

    public void UpdateMenuTexts() => _menu = null;

    public bool ShowBalloon(string title, string message)
    {
        if (_disposed || !_added)
        {
            return false;
        }

        var data = BuildData();
        data.Flags |= NifInfo;
        data.InfoTitle = title.Length > 60 ? title[..60] : title;
        data.Info = message.Length > 250 ? message[..250] : message;
        data.InfoFlags = NiifInfo;
        data.TimeoutOrVersion = 10_000;
        return Shell_NotifyIconW(NimModify, ref data);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_added)
        {
            var data = BuildData();
            Shell_NotifyIconW(NimDelete, ref data);
            _added = false;
        }

        _source.RemoveHook(WndProc);
        _source.Dispose();

        if (_ownsIcon && _icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
        }
    }

    private void AddIcon()
    {
        var data = BuildData();
        _added = Shell_NotifyIconW(NimAdd, ref data);
    }

    private NotifyIconData BuildData() => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(),
        Hwnd = _source.Handle,
        Id = 1,
        Flags = NifMessage | NifIcon | NifTip,
        CallbackMessage = WmCallback,
        Icon = _icon,
        Tip = _tooltip,
        Info = "",
        InfoTitle = "",
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmCallback)
        {
            var mouseMsg = lParam.ToInt32() & 0xFFFF;
            if (mouseMsg == WmLButtonUp)
            {
                _onToggleFlyout();
                handled = true;
            }
            else if (mouseMsg == WmLButtonDblClk)
            {
                _onShowMain();
                handled = true;
            }
            else if (mouseMsg == WmRButtonUp)
            {
                ShowContextMenu();
                handled = true;
            }
            else if (mouseMsg == NinBalloonUserClick)
            {
                if (_onBalloonClicked is not null)
                {
                    _onBalloonClicked();
                }
                else
                {
                    _onOpenPage(Page.CleanupHub);
                }

                handled = true;
            }
        }
        else if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            AddIcon();
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        // Always reflect live orb visibility and localized labels when opening the tray menu.
        var menu = BuildContextMenu();
        _menu = menu;
        SetForegroundWindow(_source.Handle);
        menu.IsOpen = true;
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(MakeItem(Loc.Get("Tray_OpenMain"), _onShowMain));
        menu.Items.Add(MakeItem(Loc.Get("Nav_Check"), () => _onOpenPage(Page.Home)));
        menu.Items.Add(MakeItem(Loc.Get("Nav_Cleanup"), () => _onOpenPage(Page.Cleanup)));
        menu.Items.Add(MakeItem(Loc.Get("Nav_Space"), () => _onOpenPage(Page.Space)));
        if (_onOpenBootTrend is not null)
        {
            menu.Items.Add(MakeItem(Loc.Get("Tray_OpenBootTrend"), _onOpenBootTrend));
        }

        menu.Items.Add(MakeItem(Loc.Get("Nav_Popups"), () => _onOpenPage(Page.Popups)));
        if (_onToggleMonitor is not null)
        {
            var visible = _isMonitorVisible?.Invoke() == true;
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeItem(Loc.Get(visible ? "Tray_MonitorHide" : "Tray_MonitorShow"), _onToggleMonitor));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem(Loc.Get("Tray_Exit"), _onExit));
        return menu;
    }

    private static MenuItem MakeItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static string TrimTip(string tip) =>
        tip.Length > 120 ? tip[..120] : tip;
}
