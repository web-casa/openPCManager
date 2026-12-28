namespace OpenPCManager.Core;

public enum DesktopMonitorEdge
{
    None,
    Left,
    Right,
    Top,
    Bottom,
}

public readonly record struct MonitorRect(double Left, double Top, double Width, double Height);

public readonly record struct MonitorPoint(double Left, double Top);

public sealed class DesktopMonitorSettings
{
    public const double MinOpacity = 0.25;
    public const double MaxOpacity = 1.00;
    public const double DefaultOpacity = 0.90;

    /// <summary>Off by default so users opt into the floating desktop monitor.</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>Off by default to avoid obscuring active work windows.</summary>
    public bool TopMost { get; set; } = false;

    public double Opacity { get; set; } = DefaultOpacity;

    public DesktopMonitorEdge AutoHideEdge { get; set; } = DesktopMonitorEdge.None;

    public bool ShowCpu { get; set; } = true;

    public bool ShowRam { get; set; } = true;

    public bool ShowNet { get; set; } = true;

    public bool ShowTemp { get; set; } = true;

    public double? Left { get; set; }

    public double? Top { get; set; }

    public DesktopMonitorSettings Sanitize()
    {
        if (!Enum.IsDefined(AutoHideEdge))
        {
            AutoHideEdge = DesktopMonitorEdge.None;
        }

        Opacity = double.IsFinite(Opacity)
            ? Math.Clamp(Opacity, MinOpacity, MaxOpacity)
            : DefaultOpacity;

        if (Left is { } l && !double.IsFinite(l))
        {
            Left = null;
        }

        if (Top is { } t && !double.IsFinite(t))
        {
            Top = null;
        }

        return this;
    }
}

/// <summary>
/// Pure geometry helpers for clamping and edge-snapping the desktop monitor overlay to a screen work area.
/// </summary>
public static class DesktopMonitorLayout
{
    public const double DefaultSnapThreshold = 16.0;

    public static MonitorPoint ClampToWorkArea(
        double left,
        double top,
        double width,
        double height,
        MonitorRect workArea)
    {
        var safeAreaLeft = double.IsFinite(workArea.Left) ? workArea.Left : 0.0;
        var safeAreaTop = double.IsFinite(workArea.Top) ? workArea.Top : 0.0;
        var safeAreaWidth = double.IsFinite(workArea.Width) && workArea.Width > 0 ? workArea.Width : 0.0;
        var safeAreaHeight = double.IsFinite(workArea.Height) && workArea.Height > 0 ? workArea.Height : 0.0;
        var safeWidth = double.IsFinite(width) && width > 0 ? width : 0.0;
        var safeHeight = double.IsFinite(height) && height > 0 ? height : 0.0;

        var maxLeft = safeAreaLeft + Math.Max(0.0, safeAreaWidth - safeWidth);
        var maxTop = safeAreaTop + Math.Max(0.0, safeAreaHeight - safeHeight);

        var clampedLeft = double.IsFinite(left)
            ? Math.Clamp(left, safeAreaLeft, maxLeft)
            : safeAreaLeft;
        var clampedTop = double.IsFinite(top)
            ? Math.Clamp(top, safeAreaTop, maxTop)
            : safeAreaTop;

        return new MonitorPoint(clampedLeft, clampedTop);
    }

    public static DesktopMonitorEdge SnapEdge(
        double left,
        double top,
        double width,
        double height,
        MonitorRect workArea,
        double threshold = DefaultSnapThreshold)
    {
        if (!double.IsFinite(left)
            || !double.IsFinite(top)
            || !double.IsFinite(width)
            || !double.IsFinite(height)
            || !double.IsFinite(workArea.Left)
            || !double.IsFinite(workArea.Top)
            || !double.IsFinite(workArea.Width)
            || !double.IsFinite(workArea.Height)
            || !double.IsFinite(threshold)
            || threshold <= 0.0
            || workArea.Width <= 0.0
            || workArea.Height <= 0.0)
        {
            return DesktopMonitorEdge.None;
        }

        var right = workArea.Left + workArea.Width;
        var bottom = workArea.Top + workArea.Height;

        var distLeft = Math.Abs(left - workArea.Left);
        var distRight = Math.Abs(right - (left + Math.Max(0.0, width)));
        var distTop = Math.Abs(top - workArea.Top);
        var distBottom = Math.Abs(bottom - (top + Math.Max(0.0, height)));

        var bestEdge = DesktopMonitorEdge.None;
        var bestDistance = threshold;

        if (distLeft <= bestDistance)
        {
            bestDistance = distLeft;
            bestEdge = DesktopMonitorEdge.Left;
        }

        if (distRight < bestDistance || (bestEdge == DesktopMonitorEdge.None && distRight <= bestDistance))
        {
            bestDistance = distRight;
            bestEdge = DesktopMonitorEdge.Right;
        }

        if (distTop < bestDistance || (bestEdge == DesktopMonitorEdge.None && distTop <= bestDistance))
        {
            bestDistance = distTop;
            bestEdge = DesktopMonitorEdge.Top;
        }

        if (distBottom < bestDistance || (bestEdge == DesktopMonitorEdge.None && distBottom <= bestDistance))
        {
            bestEdge = DesktopMonitorEdge.Bottom;
        }

        return bestEdge;
    }

    public static MonitorPoint ApplyEdgeSnap(
        double left,
        double top,
        double width,
        double height,
        MonitorRect workArea,
        DesktopMonitorEdge edge)
    {
        var clamped = ClampToWorkArea(left, top, width, height, workArea);
        var safeWidth = double.IsFinite(width) && width > 0 ? width : 0.0;
        var safeHeight = double.IsFinite(height) && height > 0 ? height : 0.0;

        return edge switch
        {
            DesktopMonitorEdge.Left => new MonitorPoint(workArea.Left, clamped.Top),
            DesktopMonitorEdge.Right => new MonitorPoint(workArea.Left + Math.Max(0.0, workArea.Width - safeWidth), clamped.Top),
            DesktopMonitorEdge.Top => new MonitorPoint(clamped.Left, workArea.Top),
            DesktopMonitorEdge.Bottom => new MonitorPoint(clamped.Left, workArea.Top + Math.Max(0.0, workArea.Height - safeHeight)),
            _ => clamped,
        };
    }
}
