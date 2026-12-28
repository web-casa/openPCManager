namespace OpenPCManager.Core.Hardware;

public static class HardwarePolicy
{
    public const int WarningTemperatureCelsius = 60;
    public const int CriticalTemperatureCelsius = 75;
    public const int WarningWearPercent = 80;
    public const int CriticalWearPercent = 95;
    public const double HealthyBatteryPercent = 80.0;
    public const double WarningBatteryPercent = 60.0;
    public const int MaxStorageReliabilityEntries = 32;

    /// <summary>
    /// Computes battery health ratio (full-charged / designed). Returns <c>null</c> when either
    /// capacity is missing or designed capacity is zero; never invents a value.
    /// </summary>
    public static double? CalculateBatteryHealthPercent(uint? designedMWh, uint? fullChargedMWh)
    {
        if (designedMWh is null or 0 || fullChargedMWh is null)
        {
            return null;
        }

        var pct = (double)fullChargedMWh.Value / designedMWh.Value * 100.0;
        if (!double.IsFinite(pct) || pct < 0)
        {
            return null;
        }

        return Math.Round(Math.Clamp(pct, 0.0, 105.0), 1);
    }

    public static HardwareHealthLevel ClassifyBatteryHealth(BatteryHealthInfo battery)
    {
        ArgumentNullException.ThrowIfNull(battery);
        if (!battery.Present || battery.HealthPercent is not { } pct || !double.IsFinite(pct))
        {
            return HardwareHealthLevel.Unknown;
        }

        return pct >= HealthyBatteryPercent ? HardwareHealthLevel.Healthy
            : pct >= WarningBatteryPercent ? HardwareHealthLevel.Warning
            : HardwareHealthLevel.Critical;
    }

    /// <summary>
    /// Classifies physical disk health from Windows Storage WMI status and optional elevated
    /// reliability telemetry. Never reports <see cref="HardwareHealthLevel.Healthy"/> when
    /// status is unreadable or unknown.
    /// </summary>
    public static HardwareHealthLevel ClassifyDiskHealth(
        int? wmiHealthStatus,
        string? operationalStatus,
        DiskReliabilityInfo? reliability)
    {
        if (wmiHealthStatus == 2
            || reliability?.MediaErrors > 0
            || reliability?.TemperatureCelsius >= CriticalTemperatureCelsius
            || reliability?.WearPercent >= CriticalWearPercent)
        {
            return HardwareHealthLevel.Critical;
        }

        var op = operationalStatus?.Trim() ?? "";
        var opDegraded = op.Contains("Degraded", StringComparison.OrdinalIgnoreCase)
            || op.Contains("Predictive Failure", StringComparison.OrdinalIgnoreCase)
            || op.Contains("Stressed", StringComparison.OrdinalIgnoreCase)
            || op.Contains("Error", StringComparison.OrdinalIgnoreCase)
            || op.Contains("Lost Communication", StringComparison.OrdinalIgnoreCase);

        if (wmiHealthStatus == 1
            || opDegraded
            || reliability?.TemperatureCelsius >= WarningTemperatureCelsius
            || reliability?.WearPercent >= WarningWearPercent
            || reliability?.ReadErrorsTotal > 0
            || reliability?.WriteErrorsTotal > 0)
        {
            return HardwareHealthLevel.Warning;
        }

        if (wmiHealthStatus == 0
            || op.Equals("OK", StringComparison.OrdinalIgnoreCase)
            || op.Equals("Healthy", StringComparison.OrdinalIgnoreCase))
        {
            return HardwareHealthLevel.Healthy;
        }

        return HardwareHealthLevel.Unknown;
    }

    public static HardwareSnapshot MergeReliability(
        HardwareSnapshot snapshot,
        IReadOnlyList<DiskReliabilityInfo> reliabilityList)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(reliabilityList);

        var byId = new Dictionary<string, DiskReliabilityInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in reliabilityList)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.DeviceId))
            {
                continue;
            }

            byId[item.DeviceId.Trim()] = item;
        }

        var matchedCount = 0;
        var updatedDisks = snapshot.Disks.Select(disk =>
        {
            var key = disk.DeviceId.Trim();
            if (!byId.TryGetValue(key, out var rel))
            {
                return disk;
            }

            matchedCount++;
            int? wmiHint = disk.Health switch
            {
                HardwareHealthLevel.Healthy => 0,
                HardwareHealthLevel.Warning => 1,
                HardwareHealthLevel.Critical => 2,
                _ => null,
            };
            var health = ClassifyDiskHealth(wmiHint, disk.OperationalStatus, rel);
            return disk with { Reliability = rel, Health = health };
        }).ToList();

        return snapshot with
        {
            Disks = updatedDisks,
            HasDeepStorageData = matchedCount > 0,
        };
    }

    public static (HardwareHealthLevel Level, int WarningCount, int CriticalCount) ComputeOverallHealth(HardwareSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var warnings = 0;
        var criticals = 0;
        var known = 0;

        foreach (var disk in snapshot.Disks)
        {
            switch (disk.Health)
            {
                case HardwareHealthLevel.Critical:
                    criticals++;
                    known++;
                    break;
                case HardwareHealthLevel.Warning:
                    warnings++;
                    known++;
                    break;
                case HardwareHealthLevel.Healthy:
                    known++;
                    break;
            }
        }

        if (snapshot.Battery.Present)
        {
            switch (ClassifyBatteryHealth(snapshot.Battery))
            {
                case HardwareHealthLevel.Critical:
                    criticals++;
                    known++;
                    break;
                case HardwareHealthLevel.Warning:
                    warnings++;
                    known++;
                    break;
                case HardwareHealthLevel.Healthy:
                    known++;
                    break;
            }
        }

        if (criticals > 0)
        {
            return (HardwareHealthLevel.Critical, warnings, criticals);
        }

        if (warnings > 0)
        {
            return (HardwareHealthLevel.Warning, warnings, criticals);
        }

        return (known > 0 ? HardwareHealthLevel.Healthy : HardwareHealthLevel.Unknown, 0, 0);
    }

    public static int? NormalizeTemperature(int? rawCelsius) =>
        rawCelsius is > 0 and <= 150 ? rawCelsius : null;

    public static int? NormalizeWearPercent(int? rawWear) =>
        rawWear is >= 0 and <= 255 ? rawWear : null;
}
