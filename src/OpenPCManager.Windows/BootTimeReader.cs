using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Security.Principal;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using OpenPCManager.Core.Startup;

namespace OpenPCManager.Windows;

/// <summary>
/// Strictly read-only Windows boot time reader.
/// Tier 1: <c>Microsoft-Windows-Diagnostics-Performance/Operational</c> Event 100 &amp; 101 (separate queries).
/// Tier 2 (standard-user fallback): <c>System</c> Event 12/27/6005 + <c>Microsoft-Windows-Winlogon/Operational</c>
/// Event 812 (Event=12 StartShell, filtered in memory to the current user's SID).
/// Never requests elevation, never invokes PowerShell, and never writes slow-app names or SIDs to disk.
/// </summary>
public sealed class BootTimeReader : IBootTimeReader
{
    private const string DiagnosticsLogName = "Microsoft-Windows-Diagnostics-Performance/Operational";
    private const string SystemLogName = "System";
    private const string WinlogonLogName = "Microsoft-Windows-Winlogon/Operational";
    private const string PowerRegPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";

    private const int MaxXmlLength = 64 * 1024;
    private const int MaxEvent100Records = 60;
    private const int MaxEvent101Records = 120;
    private const int MaxSystemRecords = 300;
    private const int MaxWinlogonRecords = 300;
    private static readonly TimeSpan DiagnosticsTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan Diagnostics101Timeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan FallbackTimeout = TimeSpan.FromSeconds(6);

    private readonly BootHistoryStore? _historyStore;
    private readonly TimeProvider _clock;

    public BootTimeReader(BootHistoryStore? historyStore = null, TimeProvider? clock = null)
    {
        _historyStore = historyStore;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<BootTimeSnapshot> ReadAsync(int maxBoots = 30, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var now = _clock.GetUtcNow();
        var cap = Math.Clamp(maxBoots, 1, BootHistoryStore.MaxEntries);

        var (fastStartup, fwPostMs) = ReadPowerRegistryState();
        var currentUserSid = TryGetCurrentUserSid();

        var diag100 = await QueryWithTimeoutAsync(
            DiagnosticsLogName,
            "*[System[(EventID=100)]]",
            MaxEvent100Records,
            DiagnosticsTimeout,
            cancel).ConfigureAwait(false);

        IReadOnlyList<BootRecord> diagBoots = [];
        IReadOnlyList<BootDegradationItem> slowApps = [];
        if (diag100.Report.Status == BootChannelStatus.Available && diag100.Events.Count > 0)
        {
            var diag101 = await QueryWithTimeoutAsync(
                DiagnosticsLogName,
                "*[System[(EventID=101)]]",
                MaxEvent101Records,
                Diagnostics101Timeout,
                cancel).ConfigureAwait(false);

            (diagBoots, slowApps) = BootEventCorrelator.CorrelateDiagnostics(diag100.Events, diag101.Events, cap);
        }

        if (diagBoots.Count > 0)
        {
            var merged = _historyStore is null ? diagBoots : _historyStore.MergeAndSave(diagBoots);
            var trend = BootTrendCalculator.ComputeTrend(merged);
            return new BootTimeSnapshot(
                CapturedAtUtc: now,
                Source: BootTelemetrySource.DiagnosticsPerformance,
                DiagnosticsChannel: diag100.Report,
                SystemChannel: new BootChannelReport(SystemLogName, BootChannelStatus.Available, "Skipped (Diagnostics available)"),
                WinlogonChannel: new BootChannelReport(WinlogonLogName, BootChannelStatus.Available, "Skipped (Diagnostics available)"),
                FastStartupConfigured: fastStartup,
                LastReportedFirmwarePostMs: fwPostMs,
                RecentBoots: merged,
                SlowApps: slowApps,
                Trend: trend);
        }

        // Tier 2: standard-user fallback via System + Winlogon channels
        var sysTask = QueryWithTimeoutAsync(
            SystemLogName,
            "*[System[(Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12) or (Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27) or (Provider[@Name='EventLog'] and EventID=6005)]]",
            MaxSystemRecords,
            FallbackTimeout,
            cancel);

        var wlTask = QueryWithTimeoutAsync(
            WinlogonLogName,
            "*[System[(EventID=812)]]",
            MaxWinlogonRecords,
            FallbackTimeout,
            cancel);

        await Task.WhenAll(sysTask, wlTask).ConfigureAwait(false);

        var sysResult = sysTask.Result;
        var wlResult = wlTask.Result;
        var fallbackBoots = BootEventCorrelator.CorrelateSystemFallback(
            sysResult.Events, wlResult.Events, currentUserSid, cap);

        var source = fallbackBoots.Count > 0 ? BootTelemetrySource.SystemEventEstimate : BootTelemetrySource.Unavailable;
        var finalRecords = _historyStore is null
            ? fallbackBoots
            : (fallbackBoots.Count > 0 ? _historyStore.MergeAndSave(fallbackBoots) : _historyStore.Load());

        if (source == BootTelemetrySource.Unavailable && finalRecords.Count > 0)
        {
            source = finalRecords[^1].Source;
        }

        var fallbackTrend = BootTrendCalculator.ComputeTrend(finalRecords);
        string? unavailableReason = source == BootTelemetrySource.Unavailable
            ? (diag100.Report.Detail ?? sysResult.Report.Detail ?? "No boot events found.")
            : null;

        return new BootTimeSnapshot(
            CapturedAtUtc: now,
            Source: source,
            DiagnosticsChannel: diag100.Report,
            SystemChannel: sysResult.Report,
            WinlogonChannel: wlResult.Report,
            FastStartupConfigured: fastStartup,
            LastReportedFirmwarePostMs: fwPostMs,
            RecentBoots: finalRecords,
            SlowApps: [],
            Trend: fallbackTrend,
            UnavailableReason: unavailableReason);
    }

    private static async Task<(BootChannelReport Report, List<RawBootEvent> Events)> QueryWithTimeoutAsync(
        string logName,
        string xpath,
        int maxRecords,
        TimeSpan timeout,
        CancellationToken cancel)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        linked.CancelAfter(timeout);
        var task = Task.Run(() => QueryLogCore(logName, xpath, maxRecords, linked.Token), CancellationToken.None);
        try
        {
            return await task.WaitAsync(timeout, cancel).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            linked.Cancel();
            return (new BootChannelReport(logName, BootChannelStatus.Timeout, "Timed out reading event log."), []);
        }
    }

    private static (BootChannelReport Report, List<RawBootEvent> Events) QueryLogCore(
        string logName,
        string xpath,
        int maxRecords,
        CancellationToken cancel)
    {
        var events = new List<RawBootEvent>();
        try
        {
            var query = new EventLogQuery(logName, PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            var scanned = 0;

            while (scanned < maxRecords)
            {
                cancel.ThrowIfCancellationRequested();
                using var record = reader.ReadEvent();
                if (record is null)
                {
                    break;
                }

                scanned++;
                if (TryMapRecord(logName, record, out var raw))
                {
                    events.Add(raw);
                }
            }

            return (new BootChannelReport(logName, BootChannelStatus.Available), events);
        }
        catch (OperationCanceledException)
        {
            return (new BootChannelReport(logName, BootChannelStatus.Timeout, "Cancelled."), events);
        }
        catch (EventLogNotFoundException ex)
        {
            return (new BootChannelReport(logName, BootChannelStatus.NotFound, ex.Message), []);
        }
        catch (UnauthorizedAccessException ex)
        {
            return (new BootChannelReport(logName, BootChannelStatus.AccessDenied, ex.Message), []);
        }
        catch (EventLogException ex)
        {
            var denied = ex.Message.Contains("access", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("denied", StringComparison.OrdinalIgnoreCase);
            return (new BootChannelReport(logName, denied ? BootChannelStatus.AccessDenied : BootChannelStatus.Error, ex.Message), []);
        }
        catch (PlatformNotSupportedException ex)
        {
            return (new BootChannelReport(logName, BootChannelStatus.Error, ex.Message), []);
        }
    }

    private static bool TryMapRecord(string logName, EventRecord record, out RawBootEvent raw)
    {
        raw = default!;
        var xml = SafeGetXml(record);
        if (string.IsNullOrWhiteSpace(xml) || xml.Length > MaxXmlLength)
        {
            return false;
        }

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
            };
            using var sr = new StringReader(xml);
            using var xr = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(xr);
            var dataMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in doc.Descendants().Where(el => el.Name.LocalName == "Data"))
            {
                var name = d.Attribute("Name")?.Value;
                if (!string.IsNullOrEmpty(name))
                {
                    dataMap[name] = d.Value;
                }
            }

            var userSid = doc.Descendants()
                .FirstOrDefault(el => el.Name.LocalName == "Security")?
                .Attribute("UserID")?.Value;

            var timeCreated = record.TimeCreated is { } tc
                ? new DateTimeOffset(tc.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(tc, DateTimeKind.Local) : tc).ToUniversalTime()
                : DateTimeOffset.MinValue;
            if (timeCreated == DateTimeOffset.MinValue)
            {
                return false;
            }

            var provider = record.ProviderName ?? "";
            var eventId = record.Id;
            var recordId = record.RecordId ?? 0;

            raw = new RawBootEvent(
                Channel: logName,
                Provider: provider,
                EventId: eventId,
                RecordId: recordId,
                TimeCreatedUtc: timeCreated,
                StartTimeUtc: ParseUtcTimestamp(dataMap, "BootStartTime") ?? ParseUtcTimestamp(dataMap, "StartTime"),
                BootDurationMs: ParseInt(dataMap, "BootTime"),
                MainPathMs: ParseInt(dataMap, "MainPathBootTime"),
                PostBootMs: ParseInt(dataMap, "BootPostBootTime"),
                BootTypeCode: ParseInt(dataMap, "BootType") ?? ParseInt(dataMap, "BootMode"),
                WinlogonEventCode: ParseInt(dataMap, "Event"),
                UserSid: userSid,
                FileName: dataMap.GetValueOrDefault("FileName"),
                DisplayName: dataMap.GetValueOrDefault("Name"),
                TotalTimeMs: ParseInt(dataMap, "TotalTime"),
                DegradationTimeMs: ParseInt(dataMap, "DegradationTime"));
            return true;
        }
        catch (Exception e) when (e is XmlException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? SafeGetXml(EventRecord record)
    {
        try
        {
            return record.ToXml();
        }
        catch
        {
            return null;
        }
    }

    private static DateTimeOffset? ParseUtcTimestamp(Dictionary<string, string> map, string key)
    {
        if (!map.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;
    }

    private static int? ParseInt(Dictionary<string, string> map, string key)
    {
        if (!map.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
        {
            return val;
        }

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexVal))
        {
            return hexVal;
        }

        return null;
    }

    private static (bool? FastStartupConfigured, long? FirmwarePostMs) ReadPowerRegistryState()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PowerRegPath, writable: false);
            if (key is null)
            {
                return (null, null);
            }

            bool? fastStartup = key.GetValue("HiberbootEnabled") switch
            {
                int i when i == 1 => true,
                int i when i == 0 => false,
                _ => null,
            };

            long? fwPost = key.GetValue("FwPOSTTime") switch
            {
                int i when i > 0 && i <= 600_000 => i,
                long l when l > 0 && l <= 600_000 => l,
                _ => null,
            };

            return (fastStartup, fwPost);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return (null, null);
        }
    }

    private static string? TryGetCurrentUserSid()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value;
        }
        catch
        {
            return null;
        }
    }
}
