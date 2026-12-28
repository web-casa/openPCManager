using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenPCManager.Core.Hardware;

public sealed record HardwareHistorySample(
    DateTimeOffset TimestampUtc,
    double CpuPercent,
    long RamUsedBytes,
    long RamTotalBytes,
    double? GpuPercent = null,
    long? DiskFreeBytes = null,
    int? DiskTempCelsius = null,
    int? DiskWearPercent = null,
    double? BatteryHealthPercent = null,
    uint? BatteryCycleCount = null,
    int? BatteryChargePercent = null,
    long? NetUpBytesPerSec = null,
    long? NetDownBytesPerSec = null)
{
    [JsonIgnore]
    public double? RamPercent => RamTotalBytes > 0 && RamUsedBytes >= 0
        ? Math.Round(Math.Clamp((double)RamUsedBytes / RamTotalBytes * 100.0, 0.0, 100.0), 1)
        : null;

    public static HardwareHistorySample FromSnapshot(
        HardwareSnapshot snapshot,
        double cpuPercent = 0,
        double? gpuPercent = null,
        long? diskFreeBytes = null,
        long? netUpBytesPerSec = null,
        long? netDownBytesPerSec = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        int? maxTemp = null;
        int? maxWear = null;
        foreach (var disk in snapshot.Disks)
        {
            if (disk.Reliability?.TemperatureCelsius is { } temp)
            {
                maxTemp = maxTemp is null ? temp : Math.Max(maxTemp.Value, temp);
            }

            if (disk.Reliability?.WearPercent is { } wear)
            {
                maxWear = maxWear is null ? wear : Math.Max(maxWear.Value, wear);
            }
        }

        return new HardwareHistorySample(
            TimestampUtc: snapshot.CapturedAt.ToUniversalTime(),
            CpuPercent: SanitizePercent(cpuPercent) ?? 0.0,
            RamUsedBytes: Math.Max(0, snapshot.Memory.UsedBytes),
            RamTotalBytes: Math.Max(0, snapshot.Memory.TotalBytes),
            GpuPercent: SanitizePercent(gpuPercent),
            DiskFreeBytes: diskFreeBytes is >= 0 ? diskFreeBytes : null,
            DiskTempCelsius: HardwarePolicy.NormalizeTemperature(maxTemp),
            DiskWearPercent: HardwarePolicy.NormalizeWearPercent(maxWear),
            BatteryHealthPercent: snapshot.Battery.Present ? SanitizeFinite(snapshot.Battery.HealthPercent) : null,
            BatteryCycleCount: snapshot.Battery.Present ? snapshot.Battery.CycleCount : null,
            BatteryChargePercent: snapshot.Battery.Present && snapshot.Battery.ChargePercent is >= 0 and <= 100
                ? snapshot.Battery.ChargePercent
                : null,
            NetUpBytesPerSec: netUpBytesPerSec is >= 0 ? netUpBytesPerSec : null,
            NetDownBytesPerSec: netDownBytesPerSec is >= 0 ? netDownBytesPerSec : null);
    }

    internal HardwareHistorySample Sanitize() => this with
    {
        TimestampUtc = TimestampUtc.ToUniversalTime(),
        CpuPercent = SanitizePercent(CpuPercent) ?? 0.0,
        RamUsedBytes = Math.Max(0, RamUsedBytes),
        RamTotalBytes = Math.Max(0, RamTotalBytes),
        GpuPercent = SanitizePercent(GpuPercent),
        DiskFreeBytes = DiskFreeBytes is >= 0 ? DiskFreeBytes : null,
        DiskTempCelsius = HardwarePolicy.NormalizeTemperature(DiskTempCelsius),
        DiskWearPercent = HardwarePolicy.NormalizeWearPercent(DiskWearPercent),
        BatteryHealthPercent = SanitizeFinite(BatteryHealthPercent),
        BatteryChargePercent = BatteryChargePercent is >= 0 and <= 100 ? BatteryChargePercent : null,
        NetUpBytesPerSec = NetUpBytesPerSec is >= 0 ? NetUpBytesPerSec : null,
        NetDownBytesPerSec = NetDownBytesPerSec is >= 0 ? NetDownBytesPerSec : null,
    };

    private static double? SanitizePercent(double? value)
    {
        if (value is not { } v || !double.IsFinite(v))
        {
            return null;
        }

        return Math.Round(Math.Clamp(v, 0.0, 100.0), 2);
    }

    private static double? SanitizeFinite(double? value)
    {
        if (value is not { } v || !double.IsFinite(v))
        {
            return null;
        }

        return Math.Round(v, 2);
    }
}

public sealed record HardwareTrendSummary(
    string Metric,
    double Min,
    double Max,
    double Average,
    double Delta,
    int SampleCount,
    TimeSpan Span,
    double Earliest,
    double Latest);

/// <summary>
/// Thread-safe, atomic JSON ring store for hardware history samples.
/// Always keeps at most <see cref="MaxSamples"/> newest snapshots (default and hard cap 90),
/// ordered chronologically by UTC timestamp.
/// </summary>
public sealed class HardwareHistoryStore
{
    public const int DefaultMaxSamples = 90;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly Lock _gate = new();

    public HardwareHistoryStore(string path, int maxSamples = DefaultMaxSamples)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("History store path cannot be empty.", nameof(path));
        }

        _path = path;
        MaxSamples = Math.Clamp(maxSamples, 1, DefaultMaxSamples);
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager",
        "hardware-history.json");

    public int MaxSamples { get; }

    /// <summary>Loads samples sorted chronologically (capped to <see cref="MaxSamples"/> newest). Returns empty on missing or corrupt files.</summary>
    public IReadOnlyList<HardwareHistorySample> Load()
    {
        lock (_gate)
        {
            return LoadCore();
        }
    }

    /// <summary>Normalizes, sorts, caps to <see cref="MaxSamples"/> newest, and atomically writes the full sample list.</summary>
    public bool Save(IEnumerable<HardwareHistorySample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var normalized = NormalizeAndCap(samples, MaxSamples);
        lock (_gate)
        {
            return SaveCore(normalized);
        }
    }

    /// <summary>Appends one sample, trims to <see cref="MaxSamples"/> newest, persists atomically, and returns the resulting chronological list.</summary>
    public IReadOnlyList<HardwareHistorySample> Record(HardwareHistorySample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        lock (_gate)
        {
            var current = LoadCore();
            var combined = new List<HardwareHistorySample>(current.Count + 1);
            combined.AddRange(current);
            combined.Add(sample);
            var normalized = NormalizeAndCap(combined, MaxSamples);
            SaveCore(normalized);
            return normalized;
        }
    }

    /// <summary>Deletes the persisted history file if present.</summary>
    public bool Clear()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_path))
                {
                    File.Delete(_path);
                }

                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    public static IReadOnlyList<HardwareHistorySample> NormalizeAndCap(
        IEnumerable<HardwareHistorySample> samples,
        int maxSamples = DefaultMaxSamples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var cap = Math.Clamp(maxSamples, 1, DefaultMaxSamples);
        var ordered = samples
            .Where(static s => s is not null)
            .Select(static s => s.Sanitize())
            .OrderBy(static s => s.TimestampUtc)
            .ToList();

        if (ordered.Count <= cap)
        {
            return ordered;
        }

        return ordered.GetRange(ordered.Count - cap, cap);
    }

    public static IReadOnlyDictionary<string, HardwareTrendSummary> ComputeTrends(IEnumerable<HardwareHistorySample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var ordered = samples
            .Where(static s => s is not null)
            .Select(static s => s.Sanitize())
            .OrderBy(static s => s.TimestampUtc)
            .ToList();

        var result = new Dictionary<string, HardwareTrendSummary>(StringComparer.Ordinal);
        AddTrend(result, ordered, "cpuPercent", static s => s.CpuPercent);
        AddTrend(result, ordered, "ramUsedBytes", static s => s.RamUsedBytes);
        AddTrend(result, ordered, "ramPercent", static s => s.RamPercent);
        AddTrend(result, ordered, "gpuPercent", static s => s.GpuPercent);
        AddTrend(result, ordered, "diskFreeBytes", static s => s.DiskFreeBytes);
        AddTrend(result, ordered, "diskTempCelsius", static s => s.DiskTempCelsius);
        AddTrend(result, ordered, "diskWearPercent", static s => s.DiskWearPercent);
        AddTrend(result, ordered, "batteryHealthPercent", static s => s.BatteryHealthPercent);
        AddTrend(result, ordered, "batteryChargePercent", static s => s.BatteryChargePercent);
        AddTrend(result, ordered, "batteryCycleCount", static s => s.BatteryCycleCount is { } c ? c : null);
        AddTrend(result, ordered, "netUpBytesPerSec", static s => s.NetUpBytesPerSec);
        AddTrend(result, ordered, "netDownBytesPerSec", static s => s.NetDownBytesPerSec);
        return result;
    }

    public static HardwareTrendSummary? ComputeTrend(
        IEnumerable<HardwareHistorySample> samples,
        string metric,
        Func<HardwareHistorySample, double?> selector)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentException.ThrowIfNullOrWhiteSpace(metric);
        ArgumentNullException.ThrowIfNull(selector);

        var points = samples
            .Where(static s => s is not null)
            .Select(static s => s.Sanitize())
            .OrderBy(static s => s.TimestampUtc)
            .Select(s => (s.TimestampUtc, Value: selector(s)))
            .Where(static p => p.Value is { } v && double.IsFinite(v))
            .Select(static p => (p.TimestampUtc, Value: p.Value!.Value))
            .ToList();

        if (points.Count == 0)
        {
            return null;
        }

        var min = points[0].Value;
        var max = points[0].Value;
        var sum = 0.0;
        foreach (var point in points)
        {
            if (point.Value < min)
            {
                min = point.Value;
            }

            if (point.Value > max)
            {
                max = point.Value;
            }

            sum += point.Value;
        }

        var earliest = points[0].Value;
        var latest = points[^1].Value;
        var avg = sum / points.Count;
        var span = points[^1].TimestampUtc - points[0].TimestampUtc;

        return new HardwareTrendSummary(
            Metric: metric,
            Min: Math.Round(min, 2),
            Max: Math.Round(max, 2),
            Average: Math.Round(avg, 2),
            Delta: Math.Round(latest - earliest, 2),
            SampleCount: points.Count,
            Span: span < TimeSpan.Zero ? TimeSpan.Zero : span,
            Earliest: Math.Round(earliest, 2),
            Latest: Math.Round(latest, 2));
    }

    private static void AddTrend(
        Dictionary<string, HardwareTrendSummary> target,
        IReadOnlyList<HardwareHistorySample> ordered,
        string metric,
        Func<HardwareHistorySample, double?> selector)
    {
        if (ComputeTrend(ordered, metric, selector) is { } summary)
        {
            target[metric] = summary;
        }
    }

    private IReadOnlyList<HardwareHistorySample> LoadCore()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return [];
            }

            var raw = File.ReadAllText(_path);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return [];
            }

            var parsed = JsonSerializer.Deserialize<List<HardwareHistorySample>>(raw, JsonOptions);
            return parsed is null ? [] : NormalizeAndCap(parsed, MaxSamples);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return [];
        }
    }

    private bool SaveCore(IReadOnlyList<HardwareHistorySample> normalized)
    {
        var temp = _path + ".tmp";
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var payload = JsonSerializer.SerializeToUtf8Bytes(normalized, JsonOptions);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(payload);
                stream.Flush(flushToDisk: true);
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(temp, _path, overwrite: true);
                    return true;
                }
                catch (Exception e) when (attempt < 10 && e is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDeleteQuietly(temp);
            return false;
        }
    }

    private static void TryDeleteQuietly(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public sealed record HardwareReportOptions(
    bool RedactSensitiveData = true,
    string? HostName = null,
    string? UserName = null,
    IReadOnlyList<string>? SerialNumbers = null,
    IReadOnlyList<string>? UserProfilePaths = null);

/// <summary>
/// Exports hardware snapshots and optional history trends to Markdown or JSON.
/// Redacts user profile paths, hostnames, usernames, and serial numbers by default.
/// </summary>
public static partial class HardwareReportExporter
{
    public const string RedactedPlaceholder = "[REDACTED]";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed record HardwareReportDocument(
        DateTimeOffset ExportedAtUtc,
        bool Redacted,
        HardwareHealthLevel OverallHealth,
        int WarningCount,
        int CriticalCount,
        string? HostName,
        string? UserName,
        IReadOnlyList<string>? SerialNumbers,
        HardwareSnapshot Snapshot,
        IReadOnlyList<HardwareHistorySample> History,
        IReadOnlyDictionary<string, HardwareTrendSummary> Trends);

    public static string ExportMarkdown(
        HardwareSnapshot snapshot,
        IReadOnlyList<HardwareHistorySample>? history = null,
        HardwareReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var effective = options ?? new HardwareReportOptions();
        var redact = effective.RedactSensitiveData;
        var cleanSnapshot = redact ? RedactSnapshot(snapshot, effective) : snapshot;
        var orderedHistory = history is null ? [] : HardwareHistoryStore.NormalizeAndCap(history);
        var trends = HardwareHistoryStore.ComputeTrends(orderedHistory);
        var (overall, warnings, criticals) = HardwarePolicy.ComputeOverallHealth(cleanSnapshot);

        var sb = new StringBuilder();
        sb.AppendLine("# Hardware Report");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Captured (UTC):** {cleanSnapshot.CapturedAt.ToUniversalTime():O}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Overall Health:** {overall} (Warnings: {warnings}, Critical: {criticals})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Redacted:** {(redact ? "Yes" : "No")}");

        if (!string.IsNullOrWhiteSpace(effective.HostName))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- **Host:** {(redact ? RedactedPlaceholder : effective.HostName)}");
        }

        if (!string.IsNullOrWhiteSpace(effective.UserName))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- **User:** {(redact ? RedactedPlaceholder : effective.UserName)}");
        }

        if (effective.SerialNumbers is { Count: > 0 } serials)
        {
            var rendered = redact
                ? string.Join(", ", serials.Select(static _ => RedactedPlaceholder))
                : string.Join(", ", serials);
            sb.AppendLine(CultureInfo.InvariantCulture, $"- **Serial Numbers:** {rendered}");
        }

        sb.AppendLine();
        sb.AppendLine("## CPU");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Name:** {cleanSnapshot.Cpu.Name}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Manufacturer:** {cleanSnapshot.Cpu.Manufacturer}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Cores / Logical:** {cleanSnapshot.Cpu.PhysicalCores} / {cleanSnapshot.Cpu.LogicalProcessors}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Clock (Current / Max MHz):** {cleanSnapshot.Cpu.CurrentClockMHz} / {cleanSnapshot.Cpu.MaxClockMHz}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Architecture:** {cleanSnapshot.Cpu.Architecture}");

        sb.AppendLine();
        sb.AppendLine("## Memory");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Used / Total:** {FormatGiB(cleanSnapshot.Memory.UsedBytes)} / {FormatGiB(cleanSnapshot.Memory.TotalBytes)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Available:** {FormatGiB(cleanSnapshot.Memory.AvailableBytes)}");
        foreach (var module in cleanSnapshot.Memory.Modules)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"  - {module.Slot}: {module.Manufacturer}, {FormatGiB(module.CapacityBytes)}, {module.SpeedMHz} MHz ({module.FormFactor})");
        }

        sb.AppendLine();
        sb.AppendLine("## GPUs");
        if (cleanSnapshot.Gpus.Count == 0)
        {
            sb.AppendLine("- None detected");
        }
        else
        {
            foreach (var gpu in cleanSnapshot.Gpus)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- **{gpu.Name}** ({gpu.Manufacturer}) — VRAM: {FormatGiB(gpu.DedicatedVideoMemoryBytes)}, Driver: {gpu.DriverVersion}, Status: {gpu.Status}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Motherboard");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Board:** {cleanSnapshot.Motherboard.Manufacturer} {cleanSnapshot.Motherboard.Product}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **BIOS:** {cleanSnapshot.Motherboard.BiosVendor} {cleanSnapshot.Motherboard.BiosVersion} ({cleanSnapshot.Motherboard.BiosReleaseDate})");

        sb.AppendLine();
        sb.AppendLine("## Disks");
        if (cleanSnapshot.Disks.Count == 0)
        {
            sb.AppendLine("- None detected");
        }
        else
        {
            foreach (var disk in cleanSnapshot.Disks)
            {
                var rel = disk.Reliability;
                var extra = rel is null
                    ? string.Empty
                    : $", Temp: {rel.TemperatureCelsius?.ToString(CultureInfo.InvariantCulture) ?? "n/a"} C, Wear: {rel.WearPercent?.ToString(CultureInfo.InvariantCulture) ?? "n/a"}%";
                sb.AppendLine(CultureInfo.InvariantCulture, $"- **{disk.FriendlyName}** ({disk.MediaType}/{disk.BusType}, {FormatGiB(disk.SizeBytes)}) — Health: {disk.Health}, Status: {disk.OperationalStatus}{extra}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Battery");
        if (!cleanSnapshot.Battery.Present)
        {
            sb.AppendLine("- Not present");
        }
        else
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- **Name:** {cleanSnapshot.Battery.Name} ({cleanSnapshot.Battery.Chemistry})");
            sb.AppendLine(CultureInfo.InvariantCulture, $"- **Charge:** {cleanSnapshot.Battery.ChargePercent?.ToString(CultureInfo.InvariantCulture) ?? "n/a"}% ({cleanSnapshot.Battery.PowerStatus})");
            sb.AppendLine(CultureInfo.InvariantCulture, $"- **Health:** {cleanSnapshot.Battery.HealthPercent?.ToString("0.0", CultureInfo.InvariantCulture) ?? "n/a"}%, Cycles: {cleanSnapshot.Battery.CycleCount?.ToString(CultureInfo.InvariantCulture) ?? "n/a"}");
            if (!string.IsNullOrWhiteSpace(cleanSnapshot.Battery.Note))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- **Note:** {cleanSnapshot.Battery.Note}");
            }
        }

        if (trends.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"## History Trends ({orderedHistory.Count} samples)");
            sb.AppendLine("| Metric | Min | Max | Avg | Delta | Samples | Span |");
            sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | --- |");
            foreach (var trend in trends.Values.OrderBy(static t => t.Metric, StringComparer.Ordinal))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"| {trend.Metric} | {trend.Min:0.##} | {trend.Max:0.##} | {trend.Average:0.##} | {trend.Delta:+0.##;-0.##;0} | {trend.SampleCount} | {trend.Span:c} |");
            }
        }

        var result = sb.ToString();
        return redact ? RedactText(result, effective) : result;
    }

    public static string ExportJson(
        HardwareSnapshot snapshot,
        IReadOnlyList<HardwareHistorySample>? history = null,
        HardwareReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var effective = options ?? new HardwareReportOptions();
        var redact = effective.RedactSensitiveData;
        var cleanSnapshot = redact ? RedactSnapshot(snapshot, effective) : snapshot;
        var orderedHistory = history is null ? [] : HardwareHistoryStore.NormalizeAndCap(history);
        var trends = HardwareHistoryStore.ComputeTrends(orderedHistory);
        var (overall, warnings, criticals) = HardwarePolicy.ComputeOverallHealth(cleanSnapshot);

        string? hostName = effective.HostName is null
            ? null
            : redact ? RedactedPlaceholder : effective.HostName;
        string? userName = effective.UserName is null
            ? null
            : redact ? RedactedPlaceholder : effective.UserName;
        IReadOnlyList<string>? serials = effective.SerialNumbers is null
            ? null
            : redact ? effective.SerialNumbers.Select(static _ => RedactedPlaceholder).ToList() : effective.SerialNumbers;

        var doc = new HardwareReportDocument(
            ExportedAtUtc: DateTimeOffset.UtcNow,
            Redacted: redact,
            OverallHealth: overall,
            WarningCount: warnings,
            CriticalCount: criticals,
            HostName: hostName,
            UserName: userName,
            SerialNumbers: serials,
            Snapshot: cleanSnapshot,
            History: orderedHistory,
            Trends: trends);

        return JsonSerializer.Serialize(doc, JsonOptions);
    }

    public static string RedactText(string? input, HardwareReportOptions? options = null)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var text = input;
        text = WindowsUsersBackslashRegex().Replace(text, $"$1{RedactedPlaceholder}");
        text = WindowsUsersSlashRegex().Replace(text, $"$1{RedactedPlaceholder}");
        text = SerialNumberKeyValueRegex().Replace(text, $"$1: {RedactedPlaceholder}");

        var tokens = CollectSensitiveTokens(options);
        foreach (var token in tokens)
        {
            if (token.Length <= 3 && token.All(char.IsLetterOrDigit))
            {
                text = Regex.Replace(text, $@"\b{Regex.Escape(token)}\b", RedactedPlaceholder, RegexOptions.IgnoreCase);
            }
            else
            {
                text = text.Replace(token, RedactedPlaceholder, StringComparison.OrdinalIgnoreCase);
            }
        }

        return text;
    }

    private static HardwareSnapshot RedactSnapshot(HardwareSnapshot snapshot, HardwareReportOptions options)
    {
        string R(string s) => RedactText(s, options);
        string? RN(string? s) => s is null ? null : RedactText(s, options);

        return snapshot with
        {
            Cpu = snapshot.Cpu with
            {
                Name = R(snapshot.Cpu.Name),
                Manufacturer = R(snapshot.Cpu.Manufacturer),
                Architecture = R(snapshot.Cpu.Architecture),
            },
            Memory = snapshot.Memory with
            {
                Modules = snapshot.Memory.Modules
                    .Select(m => m with
                    {
                        Slot = R(m.Slot),
                        Manufacturer = R(m.Manufacturer),
                        FormFactor = R(m.FormFactor),
                    })
                    .ToList(),
            },
            Gpus = snapshot.Gpus
                .Select(g => g with
                {
                    Name = R(g.Name),
                    Manufacturer = R(g.Manufacturer),
                    DriverVersion = R(g.DriverVersion),
                    Status = R(g.Status),
                })
                .ToList(),
            Motherboard = snapshot.Motherboard with
            {
                Manufacturer = R(snapshot.Motherboard.Manufacturer),
                Product = R(snapshot.Motherboard.Product),
                BiosVendor = R(snapshot.Motherboard.BiosVendor),
                BiosVersion = R(snapshot.Motherboard.BiosVersion),
                BiosReleaseDate = R(snapshot.Motherboard.BiosReleaseDate),
            },
            Disks = snapshot.Disks
                .Select(d => d with
                {
                    DeviceId = R(d.DeviceId),
                    FriendlyName = R(d.FriendlyName),
                    MediaType = R(d.MediaType),
                    BusType = R(d.BusType),
                    OperationalStatus = R(d.OperationalStatus),
                    Reliability = d.Reliability is null
                        ? null
                        : d.Reliability with
                        {
                            DeviceId = R(d.Reliability.DeviceId),
                            Source = R(d.Reliability.Source),
                        },
                })
                .ToList(),
            Battery = snapshot.Battery with
            {
                Name = R(snapshot.Battery.Name),
                Chemistry = R(snapshot.Battery.Chemistry),
                PowerStatus = R(snapshot.Battery.PowerStatus),
                Note = RN(snapshot.Battery.Note),
            },
        };
    }

    private static List<string> CollectSensitiveTokens(HardwareReportOptions? options)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? value, int minLength)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            var trimmed = value.Trim();
            if (trimmed.Length >= minLength)
            {
                set.Add(trimmed);
            }
        }

        // Current process environment values
        Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), 4);
        Add(Environment.GetEnvironmentVariable("USERPROFILE"), 4);
        Add(Environment.MachineName, 3);
        Add(Environment.GetEnvironmentVariable("COMPUTERNAME"), 3);
        Add(Environment.UserName, 3);
        Add(Environment.GetEnvironmentVariable("USERNAME"), 3);

        if (options is not null)
        {
            Add(options.HostName, 2);
            Add(options.UserName, 2);
            if (options.SerialNumbers is not null)
            {
                foreach (var serial in options.SerialNumbers)
                {
                    Add(serial, 2);
                }
            }

            if (options.UserProfilePaths is not null)
            {
                foreach (var profilePath in options.UserProfilePaths)
                {
                    Add(profilePath, 3);
                }
            }
        }

        return set.OrderByDescending(static t => t.Length).ToList();
    }

    private static string FormatGiB(long bytes) =>
        bytes <= 0 ? "0.00 GiB" : $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GiB";

    [GeneratedRegex(@"(?i)\b([A-Z]:\\Users\\)[^\\/\r\n""']+")]
    private static partial Regex WindowsUsersBackslashRegex();

    [GeneratedRegex(@"(?i)\b([A-Z]:/Users/)[^/\r\n""']+")]
    private static partial Regex WindowsUsersSlashRegex();

    [GeneratedRegex(@"(?i)\b(serial(?:\s*(?:number|no\.?|num))?|s/n)\s*[:=]\s*[^\s,;|""'\r\n]+")]
    private static partial Regex SerialNumberKeyValueRegex();
}
