using System.Windows;

namespace OpenPCManager.App;

/// <summary>
/// Keeps a window on the desktop. A small or strongly scaled screen (1920×1080 at 200% leaves
/// 960×516) is shorter than the design minimum, so the minimum gives way and the content scrolls.
/// </summary>
public static class WindowFit
{
    public static (Size Size, Size Minimum) Fit(Size wanted, Size minimum, Size area)
    {
        var floor = new Size(Math.Min(minimum.Width, area.Width), Math.Min(minimum.Height, area.Height));
        return (new Size(Math.Clamp(wanted.Width, floor.Width, area.Width), Math.Clamp(wanted.Height, floor.Height, area.Height)), floor);
    }

    /// <summary>Keeps the start of the window, where the title bar is, inside the screens.</summary>
    public static double Position(double wanted, double length, double start, double extent) =>
        Math.Max(start, Math.Min(wanted, start + extent - length));
}
