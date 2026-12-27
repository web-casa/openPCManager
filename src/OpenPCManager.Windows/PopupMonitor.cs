using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using OpenPCManager.Core.Popups;

namespace OpenPCManager.Windows;

/// <summary>
/// Pure user-mode popup monitor using <c>SetWinEventHook(EVENT_OBJECT_SHOW)</c> and
/// <c>EnumWindows</c>. Zero drivers, zero DLL injection, and closing uses <c>WM_CLOSE</c> only
/// after re-verifying PID, user SID, session, critical flag, and live executable path.
/// </summary>
public sealed class PopupMonitor : IPopupMonitor, IPopupWindowCloser
{
    private const uint EventObjectShow = 0x8002;
    private const uint WinEventOutOfContext = 0x0000;
    private const uint WinEventSkipOwnProcess = 0x0002;
    private const int ObjIdWindow = 0;
    private const int ChildIdSelf = 0;
    private const uint GaRoot = 2;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsPopup = 0x80000000L;
    private const long WsCaption = 0x00C00000L;
    private const long WsExTopMost = 0x00000008L;
    private const long WsExToolWindow = 0x00000080L;
    private const uint MonitorDefaultToNearest = 2;
    private const uint WmClose = 0x0010;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenUserClass = 1;
    private const int ProcessBreakOnTerminationClass = 29;

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenUser
    {
        public IntPtr UserSid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] exeName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(
        IntPtr processHandle, out FileTime creation, out FileTime exit, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(int dwProcessId, out int pSessionId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle, int tokenInfoClass, IntPtr tokenInfo, uint tokenInfoLength, out uint returnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle, int infoClass, out uint info, uint infoLength, out uint returnLength);

    private readonly WinEventDelegate _hookProc;
    private readonly int _currentPid;
    private readonly int _currentSession;
    private readonly SecurityIdentifier? _currentUser;
    private readonly IReadOnlySet<int> _ancestors;
    private readonly ConcurrentDictionary<string, string> _publisherCache = new(StringComparer.OrdinalIgnoreCase);
    private IntPtr _hook;
    private bool _disposed;

    public PopupMonitor()
    {
        _hookProc = OnWinEvent;
        _currentPid = Environment.ProcessId;
        using (var self = Process.GetCurrentProcess())
        {
            _currentSession = self.SessionId;
        }

        _currentUser = WindowsIdentity.GetCurrent().User;
        _ancestors = ProcessManager.GetAncestorPids(_currentPid);
    }

    public bool IsRunning => _hook != IntPtr.Zero;

    public event Action<ObservedWindow>? WindowObserved;

    public bool Start()
    {
        if (_disposed)
        {
            return false;
        }

        if (_hook != IntPtr.Zero)
        {
            return true;
        }

        _hook = SetWinEventHook(
            EventObjectShow, EventObjectShow, IntPtr.Zero, _hookProc, 0, 0,
            WinEventOutOfContext | WinEventSkipOwnProcess);
        return IsRunning;
    }

    public void Stop()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }

    public IReadOnlyList<ObservedWindow> SnapshotOpenWindows()
    {
        var results = new List<ObservedWindow>();
        EnumWindows((hwnd, _) =>
        {
            var observed = InspectWindow(hwnd);
            if (observed is not null)
            {
                results.Add(observed);
            }

            return true;
        }, IntPtr.Zero);
        return results;
    }

    public bool TryCloseWindow(nint handle, int expectedPid, string expectedExecutablePath)
    {
        var hwnd = (IntPtr)handle;
        if (hwnd == IntPtr.Zero
            || expectedPid <= 4
            || expectedPid == _currentPid
            || _ancestors.Contains(expectedPid)
            || string.IsNullOrWhiteSpace(expectedExecutablePath)
            || _currentUser is null
            || !IsWindow(hwnd)
            || !IsWindowVisible(hwnd))
        {
            return false;
        }

        _ = GetWindowThreadProcessId(hwnd, out var livePid);
        if (livePid != expectedPid || !ProcessIdToSessionId(livePid, out var sessionId) || sessionId != _currentSession)
        {
            return false;
        }

        var windowClass = ReadClassName(hwnd);
        var procHandle = OpenProcess(ProcessQueryLimitedInformation, false, livePid);
        if (procHandle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (!BelongsToUser(procHandle, _currentUser) || IsCriticalProcess(procHandle))
            {
                return false;
            }

            var livePath = ReadImagePath(procHandle);
            if (string.IsNullOrEmpty(livePath)
                || !string.Equals(livePath, expectedExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var imageName = Path.GetFileName(livePath);
            if (PopupPolicy.IsProtected(imageName, livePath, livePid, _currentPid, _ancestors, windowClass))
            {
                return false;
            }

            if (GetWindowRect(hwnd, out var rect))
            {
                var style = GetWindowLongPtrW(hwnd, GwlStyle).ToInt64();
                var exStyle = GetWindowLongPtrW(hwnd, GwlExStyle).ToInt64();
                var liveWindow = new ObservedWindow(
                    hwnd, (int)livePid, DateTime.MinValue, imageName, livePath, "", "", windowClass,
                    new WindowRect(rect.Left, rect.Top, rect.Right, rect.Bottom),
                    ReadMonitorWorkArea(hwnd),
                    (exStyle & WsExTopMost) != 0,
                    (style & WsPopup) != 0,
                    (exStyle & WsExToolWindow) != 0,
                    (style & WsCaption) == WsCaption,
                    DateTimeOffset.UtcNow);
                if (PopupPolicy.IsLargeMainWindow(liveWindow))
                {
                    return false;
                }
            }
        }
        finally
        {
            CloseHandle(procHandle);
        }

        return PostMessageW(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

    private void OnWinEvent(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (eventType != EventObjectShow || idObject != ObjIdWindow || idChild != ChildIdSelf || hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var observed = InspectWindow(hwnd);
            if (observed is not null)
            {
                WindowObserved?.Invoke(observed);
            }
        }
        catch (Exception)
        {
            // Never let a hook callback throw back into the message loop.
        }
    }

    private ObservedWindow? InspectWindow(IntPtr hwnd)
    {
        if (_currentUser is null
            || !IsWindowVisible(hwnd)
            || GetAncestor(hwnd, GaRoot) != hwnd
            || !GetWindowRect(hwnd, out var rect))
        {
            return null;
        }

        var bounds = new WindowRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (bounds.Width < 120 || bounds.Height < 60)
        {
            return null;
        }

        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid <= 4 || pid == _currentPid || _ancestors.Contains(pid))
        {
            return null;
        }

        if (!ProcessIdToSessionId(pid, out var sessionId) || sessionId != _currentSession)
        {
            return null;
        }

        var windowClass = ReadClassName(hwnd);
        var procHandle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (procHandle == IntPtr.Zero)
        {
            return null;
        }

        string exePath;
        DateTime startUtc;
        try
        {
            if (!BelongsToUser(procHandle, _currentUser) || IsCriticalProcess(procHandle))
            {
                return null;
            }

            exePath = ReadImagePath(procHandle) ?? "";
            if (string.IsNullOrEmpty(exePath))
            {
                return null;
            }

            startUtc = ReadStartTimeUtc(procHandle);
        }
        finally
        {
            CloseHandle(procHandle);
        }

        var imageName = Path.GetFileName(exePath);
        if (PopupPolicy.IsProtected(imageName, exePath, pid, _currentPid, _ancestors, windowClass))
        {
            return null;
        }

        var style = GetWindowLongPtrW(hwnd, GwlStyle).ToInt64();
        var exStyle = GetWindowLongPtrW(hwnd, GwlExStyle).ToInt64();
        var workArea = ReadMonitorWorkArea(hwnd);
        var title = ReadWindowText(hwnd);
        var publisher = ReadPublisher(exePath);

        return new ObservedWindow(
            Handle: hwnd,
            Pid: pid,
            ProcessStartUtc: startUtc,
            ImageName: imageName,
            ExecutablePath: exePath,
            Publisher: publisher,
            WindowTitle: title,
            WindowClass: windowClass,
            Bounds: bounds,
            MonitorWorkArea: workArea,
            IsTopMost: (exStyle & WsExTopMost) != 0,
            IsPopupStyle: (style & WsPopup) != 0,
            IsToolWindow: (exStyle & WsExToolWindow) != 0,
            HasCaption: (style & WsCaption) == WsCaption,
            ObservedAt: DateTimeOffset.UtcNow);
    }

    private WindowRect ReadMonitorWorkArea(IntPtr hwnd)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return default;
        }

        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(monitor, ref info)
            ? new WindowRect(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom)
            : default;
    }

    private string ReadPublisher(string exePath) => _publisherCache.GetOrAdd(exePath, static path =>
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(info.CompanyName))
            {
                return info.CompanyName.Trim();
            }

            return string.IsNullOrWhiteSpace(info.FileDescription) ? "" : info.FileDescription.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            return "";
        }
    });

    private static string ReadWindowText(IntPtr hwnd)
    {
        var buffer = new char[256];
        var len = GetWindowTextW(hwnd, buffer, buffer.Length);
        return len > 0 ? new string(buffer, 0, len) : "";
    }

    private static string ReadClassName(IntPtr hwnd)
    {
        var buffer = new char[256];
        var len = GetClassNameW(hwnd, buffer, buffer.Length);
        return len > 0 ? new string(buffer, 0, len) : "";
    }

    private static bool BelongsToUser(IntPtr processHandle, SecurityIdentifier expected)
    {
        if (!OpenProcessToken(processHandle, TokenQuery, out var token))
        {
            return false;
        }

        try
        {
            GetTokenInformation(token, TokenUserClass, IntPtr.Zero, 0, out var needed);
            if (needed == 0 || needed > 4096)
            {
                return false;
            }

            var buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!GetTokenInformation(token, TokenUserClass, buffer, needed, out _))
                {
                    return false;
                }

                var user = Marshal.PtrToStructure<TokenUser>(buffer);
                var sid = new SecurityIdentifier(user.UserSid);
                return sid.Equals(expected);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static bool IsCriticalProcess(IntPtr processHandle) =>
        NtQueryInformationProcess(processHandle, ProcessBreakOnTerminationClass, out var critical, sizeof(uint), out _) != 0
        || critical != 0;

    private static string? ReadImagePath(IntPtr processHandle)
    {
        var buffer = new char[1024];
        var size = (uint)buffer.Length;
        return QueryFullProcessImageNameW(processHandle, 0, buffer, ref size) && size > 0
            ? new string(buffer, 0, (int)size)
            : null;
    }

    private static DateTime ReadStartTimeUtc(IntPtr processHandle)
    {
        if (!GetProcessTimes(processHandle, out var creation, out _, out _, out _))
        {
            return DateTime.UtcNow;
        }

        var ticks = ((long)creation.HighDateTime << 32) | creation.LowDateTime;
        return ticks > 0 ? DateTime.FromFileTimeUtc(ticks) : DateTime.UtcNow;
    }
}
