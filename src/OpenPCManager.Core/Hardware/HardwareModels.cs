namespace OpenPCManager.Core.Hardware;

public enum HardwareHealthLevel
{
    Healthy,
    Warning,
    Critical,
    Unknown,
}

public sealed record CpuInfo(
    string Name,
    string Manufacturer,
    int PhysicalCores,
    int LogicalProcessors,
    uint MaxClockMHz,
    uint CurrentClockMHz,
    string Architecture);

public sealed record MemoryModuleInfo(
    string Slot,
    string Manufacturer,
    long CapacityBytes,
    uint SpeedMHz,
    string FormFactor);

public sealed record MemorySnapshot(
    long TotalBytes,
    long UsedBytes,
    long AvailableBytes,
    IReadOnlyList<MemoryModuleInfo> Modules);

public sealed record GpuInfo(
    string Name,
    string Manufacturer,
    long DedicatedVideoMemoryBytes,
    string DriverVersion,
    string Status);

public sealed record MotherboardInfo(
    string Manufacturer,
    string Product,
    string BiosVendor,
    string BiosVersion,
    string BiosReleaseDate);

public sealed record DiskReliabilityInfo(
    string DeviceId,
    int? TemperatureCelsius,
    int? WearPercent,
    long? PowerOnHours,
    long? ReadErrorsTotal,
    long? WriteErrorsTotal,
    long? MediaErrors,
    string Source);

public sealed record DiskHealthInfo(
    string DeviceId,
    string FriendlyName,
    string MediaType,
    string BusType,
    long SizeBytes,
    HardwareHealthLevel Health,
    string OperationalStatus,
    DiskReliabilityInfo? Reliability = null);

public sealed record BatteryHealthInfo(
    bool Present,
    string Name,
    string Chemistry,
    int? ChargePercent,
    string PowerStatus,
    uint? DesignedCapacityMWh,
    uint? FullChargedCapacityMWh,
    double? HealthPercent,
    uint? CycleCount,
    int? VoltageMv,
    bool IsRelativeCapacity = false,
    string? Note = null);

public sealed record HardwareSnapshot(
    DateTimeOffset CapturedAt,
    CpuInfo Cpu,
    MemorySnapshot Memory,
    IReadOnlyList<GpuInfo> Gpus,
    MotherboardInfo Motherboard,
    IReadOnlyList<DiskHealthInfo> Disks,
    BatteryHealthInfo Battery,
    bool HasDeepStorageData = false);

public interface IHardwareReader
{
    HardwareSnapshot ReadBasicSnapshot();
}
