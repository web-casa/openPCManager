namespace OpenPCManager.Core.Startup;

public enum BootMetricKind
{
    Unknown,
    DiagnosticsBootDuration,
    SystemToEventLogReady,
    SystemToShell,
}

public enum BootKind
{
    Unknown,
    ColdBoot,
    FastStartup,
    HibernateResume,
}

public enum BootTelemetrySource
{
    DiagnosticsPerformance,
    SystemEventEstimate,
    Unavailable,
}

public enum BootChannelStatus
{
    Available,
    AccessDenied,
    NotFound,
    Timeout,
    Skipped,
    Error,
}

/// <summary>Raw read-only event observation extracted from a Windows Event Log channel.</summary>
public sealed record RawBootEvent(
    string Channel,
    string Provider,
    int EventId,
    long RecordId,
    DateTimeOffset TimeCreatedUtc,
    DateTimeOffset? StartTimeUtc = null,
    int? BootDurationMs = null,
    int? MainPathMs = null,
    int? PostBootMs = null,
    int? BootTypeCode = null,
    int? WinlogonEventCode = null,
    string? UserSid = null,
    string? FileName = null,
    string? DisplayName = null,
    int? TotalTimeMs = null,
    int? DegradationTimeMs = null);

/// <summary>
/// Persisted summary of a single observed boot event.
/// Contains no slow-app names, file paths, or user SIDs.
/// </summary>
public sealed record BootRecord(
    string BootInstanceKey,
    DateTimeOffset BootStartUtc,
    int DurationMs,
    int? MainPathMs,
    int? PostBootMs,
    BootMetricKind MetricKind,
    BootKind Kind,
    BootTelemetrySource Source);

/// <summary>Memory-only slow startup item linked to a specific Diagnostics-Performance boot instance.</summary>
public sealed record BootDegradationItem(
    string? BootInstanceKey,
    string FileName,
    string DisplayName,
    int TotalTimeMs,
    int DegradationTimeMs,
    DateTimeOffset RecordedAtUtc);

public sealed record BootChannelReport(
    string ChannelName,
    BootChannelStatus Status,
    string? Detail = null);

public sealed record BootTrendSummary(
    BootMetricKind MetricKind,
    BootKind BootKind,
    int LatestMs,
    int? AveragePriorMs,
    int? DeltaVsPriorAvgMs,
    int BestMs,
    int WorstMs,
    int ComparableSampleCount);

public sealed record BootTimeSnapshot(
    DateTimeOffset CapturedAtUtc,
    BootTelemetrySource Source,
    BootChannelReport DiagnosticsChannel,
    BootChannelReport SystemChannel,
    BootChannelReport WinlogonChannel,
    bool? FastStartupConfigured,
    long? LastReportedFirmwarePostMs,
    IReadOnlyList<BootRecord> RecentBoots,
    IReadOnlyList<BootDegradationItem> SlowApps,
    BootTrendSummary? Trend,
    string? UnavailableReason = null);

public interface IBootTimeReader
{
    Task<BootTimeSnapshot> ReadAsync(int maxBoots = 30, CancellationToken cancel = default);
}

/// <summary>
/// Computes strictly comparable boot trends. Never mixes different <see cref="BootMetricKind"/>
/// or different <see cref="BootKind"/> values, and excludes the latest sample from its own baseline.
/// </summary>
public static class BootTrendCalculator
{
    public static BootTrendSummary? ComputeTrend(IReadOnlyList<BootRecord> records)
    {
        if (records.Count == 0)
        {
            return null;
        }

        var valid = records
            .Where(r => r.DurationMs > 0 && r.MetricKind != BootMetricKind.Unknown && r.BootStartUtc != default)
            .OrderBy(r => r.BootStartUtc)
            .ToList();

        if (valid.Count == 0)
        {
            return null;
        }

        var latest = valid.LastOrDefault(r => r.Kind != BootKind.HibernateResume) ?? valid[^1];
        var comparable = valid
            .Where(r => r.MetricKind == latest.MetricKind && r.Kind == latest.Kind)
            .ToList();

        if (comparable.Count == 0)
        {
            return null;
        }

        var best = comparable.Min(r => r.DurationMs);
        var worst = comparable.Max(r => r.DurationMs);

        int? avgPrior = null;
        int? deltaVsPrior = null;
        if (comparable.Count >= 2)
        {
            var prior = comparable.Take(comparable.Count - 1).ToList();
            avgPrior = (int)Math.Round(prior.Average(r => (double)r.DurationMs));
            deltaVsPrior = latest.DurationMs - avgPrior.Value;
        }

        return new BootTrendSummary(
            MetricKind: latest.MetricKind,
            BootKind: latest.Kind,
            LatestMs: latest.DurationMs,
            AveragePriorMs: avgPrior,
            DeltaVsPriorAvgMs: deltaVsPrior,
            BestMs: best,
            WorstMs: worst,
            ComparableSampleCount: comparable.Count);
    }

    public static BootKind MapBootTypeCode(int? bootTypeCode) => bootTypeCode switch
    {
        0 => BootKind.ColdBoot,
        1 => BootKind.FastStartup,
        2 => BootKind.HibernateResume,
        _ => BootKind.Unknown,
    };
}
