using System.Runtime;
using System.Runtime.InteropServices;
using OpenPCManager.App.Controls;

namespace OpenPCManager.App;

/// <summary>
/// Centralizes memory reclamation when releasing heavy views or minimizing the main window to tray.
/// </summary>
internal static class MemoryTrimmer
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSizeEx(
        IntPtr hProcess,
        IntPtr dwMinimumWorkingSetSize,
        IntPtr dwMaximumWorkingSetSize,
        uint flags);

    /// <summary>Lightweight non-blocking trim after releasing a heavy page visual tree.</summary>
    public static void TrimLight()
    {
        GC.Collect(1, GCCollectionMode.Optimized, blocking: false);
    }

    /// <summary>
    /// Full background trim invoked after the main window has closed to the system tray.
    /// Clears decoded bitmap caches, compacts the LOH once, and asks Windows to trim idle working set pages.
    /// </summary>
    public static void TrimForBackground()
    {
        SkyScene.ClearCache();
        FadePicture.ClearCache();

        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        try
        {
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1), 0);
        }
        catch (Exception)
        {
            // Best-effort OS hint only.
        }
    }
}
