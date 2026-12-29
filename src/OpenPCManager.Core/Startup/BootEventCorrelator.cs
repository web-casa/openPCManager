namespace OpenPCManager.Core.Startup;

/// <summary>
/// Pure, offline correlator turning raw Event Log observations into strictly scoped
/// <see cref="BootRecord"/> and <see cref="BootDegradationItem"/> collections.
/// Rejects negative or implausibly large intervals (clock jumps) and foreign-user Winlogon events.
/// </summary>
public static class BootEventCorrelator
{
    public const int MinValidDurationMs = 500;
    public const int MaxDiagnosticsDurationMs = 3_600_000;
    public const int MaxFallbackWindowMs = 600_000;
    public const int MaxSlowApps = 20;

    public static (IReadOnlyList<BootRecord> Boots, IReadOnlyList<BootDegradationItem> SlowApps)
        CorrelateDiagnostics(
            IReadOnlyList<RawBootEvent> event100List,
            IReadOnlyList<RawBootEvent> event101List,
            int maxBoots = 30)
    {
        var cap = Math.Clamp(maxBoots, 1, BootHistoryStore.MaxEntries);
        var boots = new List<BootRecord>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var ev in event100List.OrderByDescending(e => e.StartTimeUtc ?? e.TimeCreatedUtc))
        {
            if (ev.EventId != 100 || ev.BootDurationMs is not { } totalMs
                || totalMs < MinValidDurationMs || totalMs > MaxDiagnosticsDurationMs)
            {
                continue;
            }

            var startUtc = (ev.StartTimeUtc ?? ev.TimeCreatedUtc).ToUniversalTime();
            if (startUtc == default)
            {
                continue;
            }

            var key = $"diag-{startUtc.ToUnixTimeSeconds()}";
            if (!seenKeys.Add(key))
            {
                continue;
            }

            int? mainPath = ev.MainPathMs is >= 0 and <= MaxDiagnosticsDurationMs ? ev.MainPathMs : null;
            int? postBoot = ev.PostBootMs is >= 0 and <= MaxDiagnosticsDurationMs ? ev.PostBootMs : null;
            var kind = BootTrendCalculator.MapBootTypeCode(ev.BootTypeCode);

            boots.Add(new BootRecord(
                BootInstanceKey: key,
                BootStartUtc: startUtc,
                DurationMs: totalMs,
                MainPathMs: mainPath,
                PostBootMs: postBoot,
                MetricKind: BootMetricKind.DiagnosticsBootDuration,
                Kind: kind,
                Source: BootTelemetrySource.DiagnosticsPerformance));

            if (boots.Count >= cap)
            {
                break;
            }
        }

        boots.Sort((a, b) => a.BootStartUtc.CompareTo(b.BootStartUtc));

        var slowApps = new List<BootDegradationItem>();
        foreach (var ev in event101List)
        {
            if (ev.EventId != 101)
            {
                continue;
            }

            var rawFile = ev.FileName?.Trim() ?? "";
            var safeFileName = SafeFileNameOnly(rawFile);
            var displayName = string.IsNullOrWhiteSpace(ev.DisplayName) ? safeFileName : ev.DisplayName.Trim();
            if (string.IsNullOrWhiteSpace(safeFileName) && string.IsNullOrWhiteSpace(displayName))
            {
                continue;
            }

            var totalTime = ev.TotalTimeMs ?? 0;
            var degradation = ev.DegradationTimeMs ?? 0;
            if (totalTime < 0 || totalTime > MaxDiagnosticsDurationMs || degradation < 0 || degradation > MaxDiagnosticsDurationMs)
            {
                continue;
            }

            var recordedUtc = ev.TimeCreatedUtc.ToUniversalTime();
            var matchedBoot = FindLinkedBoot(boots, recordedUtc);
            if (matchedBoot is null)
            {
                continue;
            }

            slowApps.Add(new BootDegradationItem(
                BootInstanceKey: matchedBoot.BootInstanceKey,
                FileName: safeFileName,
                DisplayName: displayName,
                TotalTimeMs: totalTime,
                DegradationTimeMs: degradation,
                RecordedAtUtc: recordedUtc));
        }

        var orderedSlowApps = slowApps
            .OrderByDescending(a => a.DegradationTimeMs)
            .ThenByDescending(a => a.TotalTimeMs)
            .Take(MaxSlowApps)
            .ToList();

        return (boots, orderedSlowApps);
    }

    public static IReadOnlyList<BootRecord> CorrelateSystemFallback(
        IReadOnlyList<RawBootEvent> systemEvents,
        IReadOnlyList<RawBootEvent> winlogonEvents,
        string? currentUserSid,
        int maxBoots = 30)
    {
        var cap = Math.Clamp(maxBoots, 1, BootHistoryStore.MaxEntries);

        var bootStarts = systemEvents
            .Where(e => e.EventId == 12 && e.Provider.Contains("Kernel-General", StringComparison.OrdinalIgnoreCase))
            .Select(e => (StartUtc: (e.StartTimeUtc ?? e.TimeCreatedUtc).ToUniversalTime(), Event: e))
            .Where(x => x.StartUtc != default)
            .OrderBy(x => x.StartUtc)
            .ToList();

        if (bootStarts.Count == 0)
        {
            return [];
        }

        var bootTypes = systemEvents
            .Where(e => e.EventId == 27 && e.Provider.Contains("Kernel-Boot", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.TimeCreatedUtc)
            .ToList();

        var eventLogReady = systemEvents
            .Where(e => e.EventId == 6005 && e.Provider.Contains("EventLog", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.TimeCreatedUtc)
            .ToList();

        var shellFinished = string.IsNullOrWhiteSpace(currentUserSid)
            ? []
            : winlogonEvents
                .Where(e => e.EventId == 812
                    && e.WinlogonEventCode == 12
                    && string.Equals(e.UserSid, currentUserSid, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.TimeCreatedUtc)
                .ToList();

        var records = new List<BootRecord>();
        for (var i = 0; i < bootStarts.Count; i++)
        {
            var startUtc = bootStarts[i].StartUtc;
            var windowEnd = startUtc.AddMilliseconds(MaxFallbackWindowMs);
            if (i + 1 < bootStarts.Count && bootStarts[i + 1].StartUtc < windowEnd)
            {
                windowEnd = bootStarts[i + 1].StartUtc;
            }

            if (windowEnd <= startUtc)
            {
                continue;
            }

            var typeEv = bootTypes.FirstOrDefault(e =>
            {
                var diff = (e.TimeCreatedUtc.ToUniversalTime() - startUtc).TotalSeconds;
                return diff >= -2 && diff <= 15;
            });
            var kind = BootTrendCalculator.MapBootTypeCode(typeEv?.BootTypeCode);

            var shellEv = shellFinished.FirstOrDefault(e =>
            {
                var t = e.TimeCreatedUtc.ToUniversalTime();
                return t > startUtc && t <= windowEnd;
            });

            var logEv = eventLogReady.FirstOrDefault(e =>
            {
                var t = e.TimeCreatedUtc.ToUniversalTime();
                return t > startUtc && t <= windowEnd;
            });

            if (shellEv is not null)
            {
                var ms = (int)Math.Round((shellEv.TimeCreatedUtc.ToUniversalTime() - startUtc).TotalMilliseconds);
                if (ms >= MinValidDurationMs && ms <= MaxFallbackWindowMs)
                {
                    records.Add(new BootRecord(
                        BootInstanceKey: $"sys-shell-{startUtc.ToUnixTimeSeconds()}",
                        BootStartUtc: startUtc,
                        DurationMs: ms,
                        MainPathMs: null,
                        PostBootMs: null,
                        MetricKind: BootMetricKind.SystemToShell,
                        Kind: kind,
                        Source: BootTelemetrySource.SystemEventEstimate));
                    continue;
                }
            }

            if (logEv is not null)
            {
                var ms = (int)Math.Round((logEv.TimeCreatedUtc.ToUniversalTime() - startUtc).TotalMilliseconds);
                if (ms >= MinValidDurationMs && ms <= MaxFallbackWindowMs)
                {
                    records.Add(new BootRecord(
                        BootInstanceKey: $"sys-evlog-{startUtc.ToUnixTimeSeconds()}",
                        BootStartUtc: startUtc,
                        DurationMs: ms,
                        MainPathMs: null,
                        PostBootMs: null,
                        MetricKind: BootMetricKind.SystemToEventLogReady,
                        Kind: kind,
                        Source: BootTelemetrySource.SystemEventEstimate));
                }
            }
        }

        if (records.Count > cap)
        {
            records = records.Skip(records.Count - cap).ToList();
        }

        return records;
    }

    private static BootRecord? FindLinkedBoot(IReadOnlyList<BootRecord> boots, DateTimeOffset eventUtc)
    {
        BootRecord? best = null;
        var bestDiff = TimeSpan.MaxValue;
        foreach (var boot in boots)
        {
            var delta = eventUtc - boot.BootStartUtc;
            if (delta < TimeSpan.FromSeconds(-5) || delta > TimeSpan.FromSeconds(600))
            {
                continue;
            }

            var abs = delta < TimeSpan.Zero ? -delta : delta;
            if (abs < bestDiff)
            {
                bestDiff = abs;
                best = boot;
            }
        }

        return best;
    }

    private static string SafeFileNameOnly(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "";
        }

        try
        {
            var leaf = Path.GetFileName(raw.Trim().Trim('"'));
            return string.IsNullOrWhiteSpace(leaf) ? "" : (leaf.Length > 120 ? leaf[..120] : leaf);
        }
        catch (ArgumentException)
        {
            return "";
        }
    }
}
