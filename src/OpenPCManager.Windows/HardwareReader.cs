using System.ComponentModel;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Hardware.Info;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using OpenPCManager.Core.Hardware;

namespace OpenPCManager.Windows;

/// <summary>
/// Driverless hardware reader for Windows 11 (x64 &amp; ARM64).
/// Uses <c>Hardware.Info</c> (MIT), standard-user Storage WMI (<c>MSFT_PhysicalDisk</c>),
/// and native <c>IOCTL_BATTERY_QUERY_INFORMATION</c>. Bundles ZERO third-party kernel drivers.
/// </summary>
public sealed class HardwareReader : IHardwareReader
{
    private static readonly Guid GuidDevInterfaceBattery = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;

    private const uint IoctlBatteryQueryTag = 0x00294040;
    private const uint IoctlBatteryQueryInformation = 0x00294044;
    private const uint IoctlBatteryQueryStatus = 0x0029404C;
    private const int BatteryInformationLevel = 0;
    private const int BatteryDeviceNameLevel = 4;
    private const uint BatteryCapacityRelative = 0x40000000;
    private const uint BatteryPowerOnLine = 0x00000001;
    private const uint BatteryDischarging = 0x00000002;
    private const uint BatteryCharging = 0x00000004;

    public HardwareSnapshot ReadBasicSnapshot()
    {
        var hw = new HardwareInfo();

        var cpu = ReadCpu(hw);
        var memory = ReadMemory(hw);
        var gpus = ReadGpus(hw);
        var motherboard = ReadMotherboard(hw);
        var disks = ReadDisks();
        var battery = ReadBattery();

        return new HardwareSnapshot(
            DateTimeOffset.UtcNow,
            cpu,
            memory,
            gpus,
            motherboard,
            disks,
            battery,
            HasDeepStorageData: false);
    }

    private static CpuInfo ReadCpu(HardwareInfo hw)
    {
        try
        {
            hw.RefreshCPUList(includePercentProcessorTime: false, millisecondsDelayBetweenTwoMeasurements: 0, includePerformanceCounter: false);
            if (hw.CpuList.Count > 0)
            {
                var first = hw.CpuList[0];
                var cores = hw.CpuList.Sum(c => (int)c.NumberOfCores);
                var logical = hw.CpuList.Sum(c => (int)c.NumberOfLogicalProcessors);
                if (logical < Environment.ProcessorCount)
                {
                    logical = Environment.ProcessorCount;
                }

                return new CpuInfo(
                    CleanText(first.Name, "Unknown CPU"),
                    CleanText(first.Manufacturer, "—"),
                    cores > 0 ? cores : logical,
                    logical,
                    first.MaxClockSpeed,
                    first.CurrentClockSpeed,
                    RuntimeInformation.OSArchitecture.ToString());
            }
        }
        catch (Exception e) when (IsHardwareException(e))
        {
        }

        return new CpuInfo("Unknown CPU", "—", 0, Environment.ProcessorCount, 0, 0, RuntimeInformation.OSArchitecture.ToString());
    }

    private static MemorySnapshot ReadMemory(HardwareInfo hw)
    {
        long total = 0;
        long available = 0;
        var modules = new List<MemoryModuleInfo>();

        try
        {
            hw.RefreshMemoryStatus();
            total = ToClampedInt64(hw.MemoryStatus.TotalPhysical);
            available = ToClampedInt64(hw.MemoryStatus.AvailablePhysical);
        }
        catch (Exception e) when (IsHardwareException(e))
        {
        }

        try
        {
            hw.RefreshMemoryList();
            foreach (var m in hw.MemoryList)
            {
                var cap = ToClampedInt64(m.Capacity);
                if (cap <= 0)
                {
                    continue;
                }

                modules.Add(new MemoryModuleInfo(
                    CleanText(m.BankLabel, "DIMM"),
                    CleanText(m.Manufacturer, "—"),
                    cap,
                    m.Speed,
                    m.FormFactor.ToString()));
            }
        }
        catch (Exception e) when (IsHardwareException(e))
        {
        }

        var used = total >= available ? total - available : 0;
        return new MemorySnapshot(total, used, available, modules);
    }

    private static IReadOnlyList<GpuInfo> ReadGpus(HardwareInfo hw)
    {
        var list = new List<GpuInfo>();
        try
        {
            hw.RefreshVideoControllerList(refreshMonitorList: false);
            var regVram = TryReadRegistryVramMap();
            foreach (var gpu in hw.VideoControllerList)
            {
                var name = CleanText(gpu.Name, "Unknown GPU");
                var vram = ToClampedInt64(gpu.AdapterRAM);
                // WMI AdapterRAM is uint32-capped (~4 GiB); prefer 64-bit qwMemorySize from display class key when larger.
                if (regVram.TryGetValue(name, out var qwordVram) && qwordVram > vram)
                {
                    vram = qwordVram;
                }

                list.Add(new GpuInfo(
                    name,
                    CleanText(gpu.Manufacturer, "—"),
                    vram,
                    CleanText(gpu.DriverVersion, "—"),
                    CleanText(gpu.VideoModeDescription, "OK")));
            }
        }
        catch (Exception e) when (IsHardwareException(e))
        {
        }

        return list;
    }

    private static Dictionary<string, long> TryReadRegistryVramMap()
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var classKey = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", writable: false);
            if (classKey is null)
            {
                return map;
            }

            foreach (var subName in classKey.GetSubKeyNames())
            {
                if (subName.Length != 4 || !subName.All(char.IsDigit))
                {
                    continue;
                }

                using var sub = classKey.OpenSubKey(subName, writable: false);
                var desc = sub?.GetValue("DriverDesc") as string;
                if (string.IsNullOrWhiteSpace(desc))
                {
                    continue;
                }

                var raw = sub?.GetValue("HardwareInformation.qwMemorySize");
                long bytes = raw switch
                {
                    long l when l > 0 => l,
                    byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
                    int i when i > 0 => i,
                    _ => 0,
                };

                if (bytes > 0 && (!map.TryGetValue(desc, out var existing) || bytes > existing))
                {
                    map[desc.Trim()] = bytes;
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
        }

        return map;
    }

    private static MotherboardInfo ReadMotherboard(HardwareInfo hw)
    {
        var mbMaker = "—";
        var mbProduct = "—";
        var biosVendor = "—";
        var biosVersion = "—";
        var biosDate = "—";

        try
        {
            hw.RefreshMotherboardList();
            if (hw.MotherboardList.FirstOrDefault() is { } mb)
            {
                mbMaker = CleanText(mb.Manufacturer, "—");
                mbProduct = CleanText(mb.Product, "—");
            }
        }
        catch (Exception e) when (IsHardwareException(e))
        {
        }

        try
        {
            hw.RefreshBIOSList();
            if (hw.BiosList.FirstOrDefault() is { } bios)
            {
                biosVendor = CleanText(bios.Manufacturer, "—");
                biosVersion = CleanText(bios.Version, "—");
                biosDate = FormatWmiDate(bios.ReleaseDate);
            }
        }
        catch (Exception e) when (IsHardwareException(e))
        {
        }

        return new MotherboardInfo(mbMaker, mbProduct, biosVendor, biosVersion, biosDate);
    }

    private static IReadOnlyList<DiskHealthInfo> ReadDisks()
    {
        var disks = new List<DiskHealthInfo>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            var query = new ObjectQuery(
                "SELECT DeviceId, FriendlyName, MediaType, BusType, Size, HealthStatus, OperationalStatus FROM MSFT_PhysicalDisk");
            using var searcher = new ManagementObjectSearcher(scope, query)
            {
                Options = { Timeout = TimeSpan.FromSeconds(5) },
            };
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    var deviceId = CleanText(obj["DeviceId"]?.ToString(), "");
                    var name = CleanText(obj["FriendlyName"]?.ToString(), "Disk");
                    var mediaType = MapMediaType(ToNullableInt(obj["MediaType"]));
                    var busType = MapBusType(ToNullableInt(obj["BusType"]));
                    var size = ToClampedInt64(obj["Size"]);
                    var wmiHealth = ToNullableInt(obj["HealthStatus"]);
                    var opStatus = FormatOperationalStatus(obj["OperationalStatus"]);
                    var health = HardwarePolicy.ClassifyDiskHealth(wmiHealth, opStatus, reliability: null);

                    disks.Add(new DiskHealthInfo(deviceId, name, mediaType, busType, size, health, opStatus));
                }
            }
        }
        catch (Exception e) when (IsHardwareException(e))
        {
        }

        if (disks.Count > 0)
        {
            return disks
                .OrderBy(d => int.TryParse(d.DeviceId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue)
                .ThenBy(d => d.FriendlyName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // Fallback to Win32_DiskDrive ONLY when Storage WMI is unavailable; never fake Healthy.
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Index, Model, InterfaceType, Size, Status FROM Win32_DiskDrive")
            {
                Options = { Timeout = TimeSpan.FromSeconds(5) },
            };
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    var deviceId = CleanText(obj["Index"]?.ToString(), "");
                    var name = CleanText(obj["Model"]?.ToString(), "Disk");
                    var bus = CleanText(obj["InterfaceType"]?.ToString(), "Unknown");
                    var size = ToClampedInt64(obj["Size"]);
                    var status = CleanText(obj["Status"]?.ToString(), "Unknown");
                    var health = HardwarePolicy.ClassifyDiskHealth(wmiHealthStatus: null, status, reliability: null);
                    disks.Add(new DiskHealthInfo(deviceId, name, "Unspecified", bus, size, health, status));
                }
            }
        }
        catch (Exception e) when (IsHardwareException(e))
        {
        }

        return disks;
    }

    private static BatteryHealthInfo ReadBattery()
    {
        var hasPowerStatus = GetSystemPowerStatus(out var pwr);
        int? chargePct = hasPowerStatus && pwr.BatteryLifePercent <= 100 ? pwr.BatteryLifePercent : null;
        var powerStatus = !hasPowerStatus ? "Unknown"
            : pwr.ACLineStatus == 1 && (pwr.BatteryFlag & 8) != 0 ? "Charging"
            : pwr.ACLineStatus == 1 ? "AC"
            : pwr.ACLineStatus == 0 ? "Battery"
            : "Unknown";

        var devInfo = SetupDiGetClassDevsW(GuidDevInterfaceBattery, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (devInfo == new IntPtr(-1))
        {
            return hasPowerStatus && (pwr.BatteryFlag & 128) != 0
                ? new BatteryHealthInfo(false, "", "", null, "AC", null, null, null, null, null)
                : new BatteryHealthInfo(false, "", "", chargePct, powerStatus, null, null, null, null, null, Note: "Battery interface unavailable.");
        }

        try
        {
            var ifaceData = new SpDeviceInterfaceData
            {
                cbSize = Marshal.SizeOf<SpDeviceInterfaceData>(),
            };

            if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, GuidDevInterfaceBattery, 0, ref ifaceData))
            {
                return new BatteryHealthInfo(false, "", "", null, "AC", null, null, null, null, null);
            }

            SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifaceData, IntPtr.Zero, 0, out var requiredSize, IntPtr.Zero);
            if (requiredSize <= 0 || requiredSize > 4096)
            {
                return new BatteryHealthInfo(false, "", "", chargePct, powerStatus, null, null, null, null, null);
            }

            var detailPtr = Marshal.AllocHGlobal((int)requiredSize);
            try
            {
                // CRITICAL: SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize must be 8 on 64-bit, 6 on 32-bit.
                Marshal.WriteInt32(detailPtr, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifaceData, detailPtr, requiredSize, out _, IntPtr.Zero))
                {
                    return new BatteryHealthInfo(false, "", "", chargePct, powerStatus, null, null, null, null, null);
                }

                var devicePath = Marshal.PtrToStringUni(IntPtr.Add(detailPtr, 4));
                if (string.IsNullOrWhiteSpace(devicePath))
                {
                    return new BatteryHealthInfo(false, "", "", chargePct, powerStatus, null, null, null, null, null);
                }

                return QueryBatteryDevice(devicePath, chargePct, powerStatus);
            }
            finally
            {
                Marshal.FreeHGlobal(detailPtr);
            }
        }
        catch (Exception e) when (IsHardwareException(e))
        {
            return new BatteryHealthInfo(false, "", "", chargePct, powerStatus, null, null, null, null, null, Note: e.Message);
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
    }

    private static BatteryHealthInfo QueryBatteryDevice(string devicePath, int? fallbackCharge, string fallbackPower)
    {
        using var handle = CreateFileW(
            devicePath, GenericRead, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return new BatteryHealthInfo(true, "Battery", "—", fallbackCharge, fallbackPower, null, null, null, null, null, Note: "Unable to query battery handle.");
        }

        uint waitMs = 0;
        if (!DeviceIoControl(handle, IoctlBatteryQueryTag, ref waitMs, sizeof(uint), out uint tag, sizeof(uint), out _, IntPtr.Zero) || tag == 0)
        {
            return new BatteryHealthInfo(true, "Battery", "—", fallbackCharge, fallbackPower, null, null, null, null, null, Note: "No battery tag returned.");
        }

        var infoQuery = new BatteryQueryInformation
        {
            BatteryTag = tag,
            InformationLevel = BatteryInformationLevel,
            AtRate = 0,
        };

        uint? designed = null;
        uint? fullCharged = null;
        uint? cycleCount = null;
        var chemistry = "—";
        var isRelative = false;

        if (DeviceIoControl(
                handle, IoctlBatteryQueryInformation,
                ref infoQuery, Marshal.SizeOf<BatteryQueryInformation>(),
                out BatteryInformation info, Marshal.SizeOf<BatteryInformation>(),
                out _, IntPtr.Zero))
        {
            isRelative = (info.Capabilities & BatteryCapacityRelative) != 0;
            designed = info.DesignedCapacity > 0 && info.DesignedCapacity != uint.MaxValue ? info.DesignedCapacity : null;
            fullCharged = info.FullChargedCapacity > 0 && info.FullChargedCapacity != uint.MaxValue ? info.FullChargedCapacity : null;
            cycleCount = info.CycleCount > 0 ? info.CycleCount : null;
            var chemBytes = new[] { info.Chem0, info.Chem1, info.Chem2, info.Chem3 };
            var chem = Encoding.ASCII.GetString(chemBytes).Trim('\0', ' ');
            if (!string.IsNullOrWhiteSpace(chem))
            {
                chemistry = chem;
            }
        }

        var name = "Battery";
        var nameQuery = new BatteryQueryInformation
        {
            BatteryTag = tag,
            InformationLevel = BatteryDeviceNameLevel,
            AtRate = 0,
        };
        var nameBuf = new char[128];
        if (DeviceIoControl(
                handle, IoctlBatteryQueryInformation,
                ref nameQuery, Marshal.SizeOf<BatteryQueryInformation>(),
                nameBuf, nameBuf.Length * sizeof(char),
                out var nameBytes, IntPtr.Zero) && nameBytes >= 2)
        {
            var chars = Math.Min(nameBuf.Length, (int)(nameBytes / sizeof(char)));
            var parsed = new string(nameBuf, 0, chars).TrimEnd('\0').Trim();
            if (!string.IsNullOrWhiteSpace(parsed))
            {
                name = parsed;
            }
        }

        int? voltageMv = null;
        var chargePct = fallbackCharge;
        var powerStatus = fallbackPower;
        var waitStatus = new BatteryWaitStatus { BatteryTag = tag };
        if (DeviceIoControl(
                handle, IoctlBatteryQueryStatus,
                ref waitStatus, Marshal.SizeOf<BatteryWaitStatus>(),
                out BatteryStatus status, Marshal.SizeOf<BatteryStatus>(),
                out _, IntPtr.Zero))
        {
            if (status.Voltage > 0 && status.Voltage != uint.MaxValue && status.Voltage <= 100_000)
            {
                voltageMv = (int)status.Voltage;
            }

            if (fullCharged is > 0 && status.Capacity != uint.MaxValue)
            {
                chargePct = (int)Math.Clamp(Math.Round((double)status.Capacity / fullCharged.Value * 100.0), 0, 100);
            }

            powerStatus = (status.PowerState & BatteryCharging) != 0 ? "Charging"
                : (status.PowerState & BatteryDischarging) != 0 ? "Battery"
                : (status.PowerState & BatteryPowerOnLine) != 0 ? "AC"
                : fallbackPower;
        }

        var healthPct = HardwarePolicy.CalculateBatteryHealthPercent(designed, fullCharged);
        return new BatteryHealthInfo(
            Present: true,
            Name: name,
            Chemistry: chemistry,
            ChargePercent: chargePct,
            PowerStatus: powerStatus,
            DesignedCapacityMWh: designed,
            FullChargedCapacityMWh: fullCharged,
            HealthPercent: healthPct,
            CycleCount: cycleCount,
            VoltageMv: voltageMv,
            IsRelativeCapacity: isRelative);
    }

    private static string MapMediaType(int? value) => value switch
    {
        3 => "HDD",
        4 => "SSD",
        5 => "SCM",
        _ => "Unspecified",
    };

    private static string MapBusType(int? value) => value switch
    {
        7 => "USB",
        8 => "RAID",
        10 => "SAS",
        11 => "SATA",
        12 => "SD",
        14 => "Virtual",
        15 => "File-Backed",
        16 => "Storage Spaces",
        17 => "NVMe",
        _ => "Unknown",
    };

    private static string FormatOperationalStatus(object? raw)
    {
        if (raw is ushort[] arr && arr.Length > 0)
        {
            return arr[0] switch
            {
                0 => "Unknown",
                1 => "Other",
                2 => "OK",
                3 => "Degraded",
                4 => "Stressed",
                5 => "Predictive Failure",
                6 => "Error",
                7 => "Non-Recoverable Error",
                10 => "Stopped",
                12 => "No Contact",
                13 => "Lost Communication",
                14 => "Lost Power",
                15 => "Offline",
                _ => arr[0].ToString(CultureInfo.InvariantCulture),
            };
        }

        if (raw is string[] strArr && strArr.Length > 0)
        {
            return CleanText(strArr[0], "Unknown");
        }

        return CleanText(raw?.ToString(), "Unknown");
    }

    private static string FormatWmiDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "—";
        }

        var s = raw.Trim();
        if (s.Length >= 8 && s.Take(8).All(char.IsDigit))
        {
            return $"{s[..4]}-{s[4..6]}-{s[6..8]}";
        }

        return s;
    }

    private static int? ToNullableInt(object? value) => value switch
    {
        null => null,
        int i => i,
        uint u => (int)Math.Min(u, int.MaxValue),
        short s => s,
        ushort us => us,
        byte b => b,
        long l => (int)Math.Clamp(l, int.MinValue, int.MaxValue),
        ulong ul => (int)Math.Min(ul, int.MaxValue),
        _ => int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
    };

    private static long ToClampedInt64(object? value) => value switch
    {
        null => 0,
        long l => Math.Max(0, l),
        ulong ul => (long)Math.Min(ul, long.MaxValue),
        int i => Math.Max(0, i),
        uint u => u,
        _ => ulong.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? (long)Math.Min(parsed, long.MaxValue)
            : 0,
    };

    private static string CleanText(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value)
            ? fallback
            : string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool IsHardwareException(Exception e) =>
        e is ManagementException or COMException or UnauthorizedAccessException or IOException or Win32Exception or NotSupportedException;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryQueryInformation
    {
        public uint BatteryTag;
        public int InformationLevel;
        public int AtRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryInformation
    {
        public uint Capabilities;
        public byte Technology;
        public byte Reserved0;
        public byte Reserved1;
        public byte Reserved2;
        public byte Chem0;
        public byte Chem1;
        public byte Chem2;
        public byte Chem3;
        public uint DesignedCapacity;
        public uint FullChargedCapacity;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
        public uint CriticalBias;
        public uint CycleCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryWaitStatus
    {
        public uint BatteryTag;
        public uint Timeout;
        public uint PowerState;
        public uint LowCapacity;
        public uint HighCapacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryStatus
    {
        public uint PowerState;
        public uint Capacity;
        public uint Voltage;
        public int Rate;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        in Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet, IntPtr deviceInfoData, in Guid interfaceClassGuid, uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr deviceInfoSet, ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr detailData, uint detailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint ioControlCode,
        ref uint inBuffer, int inBufferSize,
        out uint outBuffer, int outBufferSize,
        out uint bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint ioControlCode,
        ref BatteryQueryInformation inBuffer, int inBufferSize,
        out BatteryInformation outBuffer, int outBufferSize,
        out uint bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint ioControlCode,
        ref BatteryQueryInformation inBuffer, int inBufferSize,
        [Out] char[] outBuffer, int outBufferSize,
        out uint bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint ioControlCode,
        ref BatteryWaitStatus inBuffer, int inBufferSize,
        out BatteryStatus outBuffer, int outBufferSize,
        out uint bytesReturned, IntPtr overlapped);
}
