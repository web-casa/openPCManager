namespace OpenPCManager.Core;

public enum DesktopMonitorMode
{
    Memory,
    Network,
    Game,
    Overview,
}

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

public sealed record DesktopMonitorReadout(
    DesktopMonitorMode Mode,
    string PrimaryText,
    string SecondaryText,
    string? TertiaryText,
    double PrimaryRatio,
    double SecondaryRatio,
    string ToneKey,
    string TooltipSummary);

public static class DesktopMonitorFormatter
{
    public static string FormatCompactRate(long bytesPerSec) => bytesPerSec switch
    {
        >= 1_048_576 => $"{bytesPerSec / 1_048_576.0:0.0}M",
        >= 1024 => $"{bytesPerSec / 1024.0:0}K",
        _ => $"{Math.Max(0, bytesPerSec)}B",
    };

    public static DesktopMonitorReadout Format(
        DesktopMonitorMode mode,
        ResourceSample sample,
        string modeLabel,
        string memLabel,
        string cpuLabel,
        string netLabel)
    {
        var cpu = Math.Clamp(sample.CpuPercent ?? 0, 0, 100);
        var ramPct = sample.MemoryTotal > 0
            ? Math.Clamp(sample.MemoryUsed * 100.0 / sample.MemoryTotal, 0, 100)
            : 0;
        var down = Math.Max(0L, sample.DownPerSecond);
        var up = Math.Max(0L, sample.UpPerSecond);
        var totalNet = down + up;

        var tooltip = $"{modeLabel}\n{cpuLabel} {cpu:0}% · {memLabel} {ramPct:0}%\n{netLabel} ↓{FormatCompactRate(down)} ↑{FormatCompactRate(up)}";

        return mode switch
        {
            DesktopMonitorMode.Network => new DesktopMonitorReadout(
                Mode: mode,
                PrimaryText: $"↓{FormatCompactRate(down)}",
                SecondaryText: $"↑{FormatCompactRate(up)}",
                TertiaryText: modeLabel,
                PrimaryRatio: Math.Clamp(Math.Log10(1 + totalNet / 1024.0) / 4.5, 0.08, 1.0),
                SecondaryRatio: cpu / 100.0,
                ToneKey: totalNet >= 10_485_760 ? "Brand" : "Good",
                TooltipSummary: tooltip),

            DesktopMonitorMode.Game => new DesktopMonitorReadout(
                Mode: mode,
                PrimaryText: $"C {cpu:0}%",
                SecondaryText: $"M {ramPct:0}%",
                TertiaryText: modeLabel,
                PrimaryRatio: Math.Max(cpu, ramPct) / 100.0,
                SecondaryRatio: cpu / 100.0,
                ToneKey: Math.Max(cpu, ramPct) >= 90 ? "Danger" : Math.Max(cpu, ramPct) >= 75 ? "Warn" : "Good",
                TooltipSummary: tooltip),

            DesktopMonitorMode.Overview => new DesktopMonitorReadout(
                Mode: mode,
                PrimaryText: $"{ramPct:0}%",
                SecondaryText: $"C {cpu:0}%",
                TertiaryText: $"⇅{FormatCompactRate(totalNet)}",
                PrimaryRatio: ramPct / 100.0,
                SecondaryRatio: cpu / 100.0,
                ToneKey: (cpu >= 90 || ramPct >= 90) ? "Danger" : (cpu >= 70 || ramPct >= 80) ? "Warn" : "Good",
                TooltipSummary: tooltip),

            _ => new DesktopMonitorReadout(
                Mode: DesktopMonitorMode.Memory,
                PrimaryText: $"{ramPct:0}%",
                SecondaryText: memLabel,
                TertiaryText: null,
                PrimaryRatio: ramPct / 100.0,
                SecondaryRatio: cpu / 100.0,
                ToneKey: ramPct >= 90 ? "Danger" : ramPct >= 78 ? "Warn" : "Good",
                TooltipSummary: tooltip),
        };
    }

    public static DesktopMonitorMode NextMode(DesktopMonitorMode current, int delta = 1)
    {
        var values = (DesktopMonitorMode[])Enum.GetValues(typeof(DesktopMonitorMode));
        var idx = Array.IndexOf(values, current);
        if (idx < 0)
        {
            return DesktopMonitorMode.Memory;
        }

        var next = (idx + delta) % values.Length;
        if (next < 0)
        {
            next += values.Length;
        }

        return values[next];
    }
}

public sealed class DesktopMonitorSettings
{
    public const double MinOpacity = 0.25;
    public const double MaxOpacity = 1.00;
    public const double DefaultOpacity = 0.90;

    /// <summary>Off by default so users opt into the floating desktop monitor.</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>Off by default to avoid obscuring active work windows.</summary>
    public bool TopMost { get; set; } = false;

    public DesktopMonitorMode Mode { get; set; } = DesktopMonitorMode.Memory;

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
        if (!Enum.IsDefined(Mode))
        {
            Mode = DesktopMonitorMode.Memory;
        }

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
