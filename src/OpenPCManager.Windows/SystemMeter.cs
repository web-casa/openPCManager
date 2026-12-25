using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using OpenPCManager.Core;

namespace OpenPCManager.Windows;

/// <summary>CPU, memory, system drive and network use. Rates compare with the previous call.</summary>
public sealed class SystemMeter : ISystemMeter
{
    private long _idle, _total, _down, _up;
    private long _at;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    public ResourceSample Sample()
    {
        double? cpu = null;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var total = kernel + user; // kernel time includes idle time
            if (_total != 0 && total > _total)
            {
                cpu = Math.Clamp(100.0 * (1 - (double)(idle - _idle) / (total - _total)), 0, 100);
            }

            (_idle, _total) = (idle, total);
        }

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref memory);

        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);

        var (down, up) = NetworkTotals();
        var now = Stopwatch.GetTimestamp();
        var seconds = _at == 0 ? 0 : Stopwatch.GetElapsedTime(_at, now).TotalSeconds;
        var downRate = seconds > 0 ? (long)(Math.Max(0, down - _down) / seconds) : 0;
        var upRate = seconds > 0 ? (long)(Math.Max(0, up - _up) / seconds) : 0;
        (_down, _up, _at) = (down, up, now);

        return new ResourceSample(
            cpu,
            (long)(memory.TotalPhysical - memory.AvailablePhysical), (long)memory.TotalPhysical,
            drive.TotalSize - drive.TotalFreeSpace, drive.TotalSize,
            downRate, upRate);
    }

    // Only adapters with a gateway, so virtual switches are not counted twice.
    private static (long Down, long Up) NetworkTotals()
    {
        long down = 0, up = 0;
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.GetIPProperties().GatewayAddresses.Count == 0)
                {
                    continue;
                }

                var statistics = adapter.GetIPStatistics();
                down += statistics.BytesReceived;
                up += statistics.BytesSent;
            }
        }
        catch (NetworkInformationException)
        {
            // An adapter disappeared while being read; the next call catches up.
        }

        return (down, up);
    }
}
