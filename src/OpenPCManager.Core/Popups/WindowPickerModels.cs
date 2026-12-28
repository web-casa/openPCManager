namespace OpenPCManager.Core.Popups;

public sealed record PickedWindowInfo(
    nint Handle,
    int Pid,
    string ProcessName,
    string ExecutablePath,
    string WindowTitle,
    string WindowClass,
    WindowRect Bounds);

public enum WindowPickerRefusalReason
{
    None,
    InvalidHandle,
    InvalidPid,
    SelfProcess,
    AncestorProcess,
    ProtectedWindowClass,
    CriticalSystemProcess,
}

public sealed record WindowPickerDecision(
    bool Allowed,
    WindowPickerRefusalReason Reason,
    string Detail = "");

/// <summary>
/// Safety rules for crosshair window picking. Refuses self/ancestor processes, Explorer desktop,
/// shell, and taskbar window classes, and critical Windows system processes.
/// </summary>
public static class WindowPickerPolicy
{
    public static readonly IReadOnlySet<string> ProtectedWindowClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TaskListThumbnailWnd",
        "ForegroundStaging",
        "EdgeUiInputTopWndClass",
        "Windows.UI.Core.CoreWindow",
    };

    public static readonly IReadOnlySet<string> CriticalSystemProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "csrss",
        "lsass",
        "winlogon",
        "services",
        "smss",
        "dwm",
        "svchost",
        "wininit",
        "system",
        "idle",
        "registry",
    };

    public static WindowPickerDecision Evaluate(
        PickedWindowInfo window,
        int currentPid,
        IReadOnlySet<int>? ancestorPids = null)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.Handle == 0)
        {
            return new(false, WindowPickerRefusalReason.InvalidHandle, "Window handle is zero.");
        }

        if (window.Pid <= 4)
        {
            return new(false, WindowPickerRefusalReason.InvalidPid, $"System PID {window.Pid} cannot be targeted.");
        }

        if (window.Pid == currentPid)
        {
            return new(false, WindowPickerRefusalReason.SelfProcess, "Cannot target the current process.");
        }

        if (ancestorPids is not null && ancestorPids.Contains(window.Pid))
        {
            return new(false, WindowPickerRefusalReason.AncestorProcess, "Cannot target an ancestor process.");
        }

        if (!string.IsNullOrWhiteSpace(window.WindowClass)
            && ProtectedWindowClasses.Contains(window.WindowClass.Trim()))
        {
            return new(false, WindowPickerRefusalReason.ProtectedWindowClass,
                $"Window class '{window.WindowClass}' is a protected shell/desktop surface.");
        }

        var stem = ExtractProcessStem(window.ProcessName, window.ExecutablePath);
        if (stem.Length > 0 && CriticalSystemProcesses.Contains(stem))
        {
            return new(false, WindowPickerRefusalReason.CriticalSystemProcess,
                $"Process '{stem}' is a critical Windows system process.");
        }

        return new(true, WindowPickerRefusalReason.None);
    }

    private static string ExtractProcessStem(string? processName, string? executablePath)
    {
        var candidate = !string.IsNullOrWhiteSpace(processName)
            ? processName.Trim()
            : !string.IsNullOrWhiteSpace(executablePath)
                ? Path.GetFileName(executablePath.Trim())
                : "";

        return candidate.Length == 0 ? "" : Path.GetFileNameWithoutExtension(candidate);
    }
}
