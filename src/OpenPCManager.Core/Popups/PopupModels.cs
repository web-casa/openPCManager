namespace OpenPCManager.Core.Popups;

public enum PopupConfidence { None, Low, Medium, High }

public enum PopupAction { Recorded, Blocked, CloseSkippedProtected, CloseFailed }

public enum PopupRuleChangeKind { Add, Remove }

public readonly record struct WindowRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
}

public sealed record ObservedWindow(
    nint Handle,
    int Pid,
    DateTime ProcessStartUtc,
    string ImageName,
    string ExecutablePath,
    string Publisher,
    string WindowTitle,
    string WindowClass,
    WindowRect Bounds,
    WindowRect MonitorWorkArea,
    bool IsTopMost,
    bool IsPopupStyle,
    bool IsToolWindow,
    bool HasCaption,
    DateTimeOffset ObservedAt);

public sealed record PopupClassification(bool IsPopup, PopupConfidence Confidence, IReadOnlyList<string> Signals);

public sealed record PopupEvent(
    string Id,
    DateTimeOffset ObservedAt,
    int Pid,
    string ImageName,
    string ExecutablePath,
    string Publisher,
    string WindowTitle,
    string WindowClass,
    int Width,
    int Height,
    PopupConfidence Confidence,
    IReadOnlyList<string> Signals,
    PopupAction Action,
    string? MatchedRuleId = null);

public sealed record PopupBlockRule(
    string Id,
    string ImageName,
    string ExecutablePath,
    string? WindowClass,
    bool Enabled,
    DateTimeOffset CreatedAt,
    int BlockedCount = 0,
    DateTimeOffset? LastBlockedAt = null);

public sealed record PopupRuleChangeRequest(
    PopupRuleChangeKind Kind,
    string RuleId,
    string ImageName,
    string ExecutablePath,
    string? WindowClass);

public sealed record PopupRuleChangeResult(
    bool Succeeded,
    PopupRuleChangeKind Kind,
    string RuleId,
    string DisplayName,
    string Reason = "");

/// <summary>Gently closes a verified window handle via WM_CLOSE. Never kills processes.</summary>
public interface IPopupWindowCloser
{
    bool TryCloseWindow(nint handle, int expectedPid, string expectedExecutablePath);
}

/// <summary>User-mode window visibility observer (zero drivers, zero DLL injection).</summary>
public interface IPopupMonitor : IDisposable
{
    bool IsRunning { get; }
    event Action<ObservedWindow>? WindowObserved;
    void Start();
    void Stop();
    IReadOnlyList<ObservedWindow> SnapshotOpenWindows();
}
