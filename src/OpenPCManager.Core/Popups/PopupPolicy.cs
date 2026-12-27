using System.Security.Cryptography;
using System.Text;
using OpenPCManager.Core.Boost;

namespace OpenPCManager.Core.Popups;

/// <summary>
/// Conservative popup classifier and hard protection rules. Protected OS/shell/security/self
/// windows and large main application windows are never classified or blocked.
/// </summary>
public static class PopupPolicy
{
    private static readonly HashSet<string> ProtectedWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd",
        "NotifyIconOverflowWindow",
        "Progman",
        "WorkerW",
        "TaskListThumbnailWnd",
        "tooltips_class32",
        "IME",
        "MSCTFIME UI",
        "EdgeUiInputTopWndClass",
        "ForegroundStaging",
        "Windows.UI.Core.CoreWindow",
        "ApplicationFrameWindow",
    };

    private static readonly string[] AdHintKeywords =
    [
        "NewsPopup",
        "AdWindow",
        "MiniNews",
        "PopWnd",
        "PromoWnd",
        "TipWnd",
        "AdPop",
        "今日热点",
        "每日推荐",
        "热点资讯",
        "迷你资讯",
    ];

    public static string MakeRuleId(string executablePath, string? windowClass)
    {
        var key = $"{(executablePath ?? "").Trim().ToLowerInvariant()}|{(windowClass ?? "").Trim().ToLowerInvariant()}";
        return "pop-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12];
    }

    public static bool IsValidRuleId(string? id) =>
        id is { Length: 16 }
        && id.StartsWith("pop-", StringComparison.Ordinal)
        && id[4..].All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    public static bool IsProtected(
        string imageName,
        string? executablePath,
        int pid,
        int currentPid,
        IReadOnlySet<int>? protectedPids = null,
        string? windowClass = null)
    {
        if (ProcessPolicy.IsProtected(imageName, executablePath, pid, currentPid, protectedPids))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(windowClass) && ProtectedWindowClasses.Contains(windowClass.Trim());
    }

    public static bool IsProtectedRuleTarget(string imageName, string? executablePath, string? windowClass = null) =>
        IsProtected(imageName, executablePath, pid: 1000, currentPid: -1, protectedPids: null, windowClass);

    public static bool IsLargeMainWindow(ObservedWindow window) =>
        window.MonitorWorkArea.Width > 0
        && window.MonitorWorkArea.Height > 0
        && window.Bounds.Width >= window.MonitorWorkArea.Width * 0.72
        && window.Bounds.Height >= window.MonitorWorkArea.Height * 0.72;

    public static PopupClassification Classify(
        ObservedWindow window,
        int currentPid,
        IReadOnlySet<int>? protectedPids = null)
    {
        if (IsProtected(window.ImageName, window.ExecutablePath, window.Pid, currentPid, protectedPids, window.WindowClass))
        {
            return new(false, PopupConfidence.None, []);
        }

        var w = window.Bounds.Width;
        var h = window.Bounds.Height;
        if (w < 120 || h < 60 || IsLargeMainWindow(window))
        {
            return new(false, PopupConfidence.None, []);
        }

        var signals = new List<string>(5);
        var hasCorner = IsCornerToast(window);
        if (hasCorner) signals.Add("corner_toast");

        var hasTopMost = window.IsTopMost && w <= 850 && h <= 650;
        if (hasTopMost) signals.Add("topmost");

        var hasBorderless = (window.IsPopupStyle || !window.HasCaption) && w <= 850 && h <= 650;
        if (hasBorderless) signals.Add("borderless_popup");

        var hasTool = window.IsToolWindow && w <= 850 && h <= 650;
        if (hasTool) signals.Add("tool_window");

        var hasAdHint = ContainsAdHint(window.WindowTitle) || ContainsAdHint(window.WindowClass);
        if (hasAdHint) signals.Add("ad_hint");

        var isPopup = hasAdHint
            || (hasCorner && (hasTopMost || hasBorderless || hasTool))
            || (hasTopMost && (hasBorderless || hasTool));
        if (!isPopup)
        {
            return new(false, PopupConfidence.None, []);
        }

        var confidence = hasAdHint || signals.Count >= 3
            ? PopupConfidence.High
            : signals.Count == 2
                ? PopupConfidence.Medium
                : PopupConfidence.Low;
        return new(true, confidence, signals);
    }

    private static bool IsCornerToast(ObservedWindow window)
    {
        var work = window.MonitorWorkArea;
        if (work.Width <= 0 || work.Height <= 0 || window.Bounds.Width > 760 || window.Bounds.Height > 560)
        {
            return false;
        }

        var nearLeft = Math.Abs(window.Bounds.Left - work.Left) <= 80;
        var nearRight = Math.Abs(window.Bounds.Right - work.Right) <= 80;
        var nearTop = Math.Abs(window.Bounds.Top - work.Top) <= 80;
        var nearBottom = Math.Abs(window.Bounds.Bottom - work.Bottom) <= 80;

        // Bottom-right, bottom-left, or top-right corners (exclude top-left only).
        return (nearRight && nearBottom) || (nearLeft && nearBottom) || (nearRight && nearTop);
    }

    private static bool ContainsAdHint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        foreach (var keyword in AdHintKeywords)
        {
            if (value.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
