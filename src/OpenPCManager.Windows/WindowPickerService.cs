using System.Runtime.InteropServices;
using OpenPCManager.Core.Popups;

namespace OpenPCManager.Windows;

public sealed record WindowPickResult(PickedWindowInfo? Window, WindowPickerDecision Decision);

/// <summary>
/// Resolves a screen point or HWND to a top-level window, reads metadata gracefully (including when
/// process image inspection is denied), and applies <see cref="WindowPickerPolicy"/>.
/// </summary>
public sealed class WindowPickerService
{
    private const uint GaRoot = 2;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect lpRect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] exeName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private readonly int _currentPid;
    private readonly IReadOnlySet<int> _ancestorPids;

    public WindowPickerService(int? currentPid = null, IReadOnlySet<int>? ancestorPids = null)
    {
        _currentPid = currentPid ?? Environment.ProcessId;
        _ancestorPids = ancestorPids ?? ProcessManager.GetAncestorPids(_currentPid);
    }

    public WindowPickResult PickAtScreenPoint(int screenX, int screenY)
    {
        var hit = WindowFromPoint(new Point { X = screenX, Y = screenY });
        if (hit == IntPtr.Zero)
        {
            return new(null, new(false, WindowPickerRefusalReason.InvalidHandle, "No window at the given screen point."));
        }

        var root = GetAncestor(hit, GaRoot);
        return InspectHandle(root != IntPtr.Zero ? root : hit);
    }

    public WindowPickResult InspectHandle(nint handle)
    {
        var hwnd = (IntPtr)handle;
        if (hwnd == IntPtr.Zero)
        {
            return new(null, new(false, WindowPickerRefusalReason.InvalidHandle, "Window handle is zero."));
        }

        _ = GetWindowThreadProcessId(hwnd, out var pid);
        var title = ReadWindowText(hwnd);
        var className = ReadClassName(hwnd);
        var bounds = GetWindowRect(hwnd, out var rect)
            ? new WindowRect(rect.Left, rect.Top, rect.Right, rect.Bottom)
            : default;

        var exePath = TryReadProcessImagePath(pid) ?? "";
        var processName = exePath.Length > 0 ? Path.GetFileName(exePath) : "";

        var info = new PickedWindowInfo(hwnd, pid, processName, exePath, title, className, bounds);
        var decision = WindowPickerPolicy.Evaluate(info, _currentPid, _ancestorPids);
        return new(info, decision);
    }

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

    private static string? TryReadProcessImagePath(int pid)
    {
        if (pid <= 4)
        {
            return null;
        }

        var procHandle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (procHandle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new char[1024];
            var size = (uint)buffer.Length;
            return QueryFullProcessImageNameW(procHandle, 0, buffer, ref size) && size > 0
                ? new string(buffer, 0, (int)size)
                : null;
        }
        finally
        {
            CloseHandle(procHandle);
        }
    }
}
