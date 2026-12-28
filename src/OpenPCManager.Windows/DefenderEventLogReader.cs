using System.Diagnostics.Eventing.Reader;
using System.Xml;
using System.Xml.Linq;
using OpenPCManager.Core.Security;

namespace OpenPCManager.Windows;

/// <summary>
/// Read-only reader for the <c>Microsoft-Windows-Windows Defender/Operational</c> event log,
/// querying ASR (1121/1122), CFA (1123/1124), and configuration change (5007) events newest first.
/// </summary>
public sealed class DefenderEventLogReader : IDefenderEventLogReader
{
    private const int MaxXmlLength = 64 * 1024;
    private readonly TimeProvider _clock;

    public DefenderEventLogReader(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    public Task<DefenderEventLogSnapshot> ReadRecentAsync(
        int maxEvents = DefenderEventClassifier.DefaultMaxEvents,
        CancellationToken cancel = default) =>
        Task.Run(() => ReadRecentCore(maxEvents, cancel), cancel);

    private DefenderEventLogSnapshot ReadRecentCore(int maxEvents, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var now = _clock.GetUtcNow();
        var cap = Math.Clamp(maxEvents, 0, DefenderEventClassifier.HardMaxEvents);
        if (cap == 0)
        {
            return new DefenderEventLogSnapshot(
                IsAvailable: true,
                AccessDenied: false,
                Events: [],
                ReadAtUtc: now,
                Truncated: false);
        }

        try
        {
            var query = new EventLogQuery(
                DefenderEventClassifier.OperationalLogName,
                PathType.LogName,
                DefenderEventClassifier.BuildXPathQuery())
            {
                ReverseDirection = true,
            };

            using var reader = new EventLogReader(query);
            var entries = new List<DefenderEventEntry>(Math.Min(cap, 64));
            var truncated = false;

            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                using var record = reader.ReadEvent();
                if (record is null)
                {
                    break;
                }

                if (entries.Count >= cap)
                {
                    truncated = true;
                    break;
                }

                entries.Add(MapRecord(record, now));
            }

            return new DefenderEventLogSnapshot(
                IsAvailable: true,
                AccessDenied: false,
                Events: entries,
                ReadAtUtc: now,
                Truncated: truncated);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (EventLogNotFoundException ex)
        {
            return new DefenderEventLogSnapshot(
                IsAvailable: false,
                AccessDenied: false,
                Events: [],
                ReadAtUtc: now,
                UnavailableReason: ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new DefenderEventLogSnapshot(
                IsAvailable: false,
                AccessDenied: true,
                Events: [],
                ReadAtUtc: now,
                UnavailableReason: ex.Message);
        }
        catch (EventLogException ex)
        {
            var accessDenied = ex.Message.Contains("access", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("denied", StringComparison.OrdinalIgnoreCase);
            return new DefenderEventLogSnapshot(
                IsAvailable: false,
                AccessDenied: accessDenied,
                Events: [],
                ReadAtUtc: now,
                UnavailableReason: ex.Message);
        }
        catch (PlatformNotSupportedException ex)
        {
            return new DefenderEventLogSnapshot(
                IsAvailable: false,
                AccessDenied: false,
                Events: [],
                ReadAtUtc: now,
                UnavailableReason: ex.Message);
        }
    }

    private static DefenderEventEntry MapRecord(EventRecord record, DateTimeOffset fallbackUtc)
    {
        var eventId = record.Id;
        var kind = DefenderEventClassifier.FromEventId(eventId);
        var timeUtc = ToUtcOffset(record.TimeCreated, fallbackUtc);
        var level = SafeGetLevelDisplayName(record);
        var message = SafeFormatDescription(record);
        var xml = SafeGetXml(record);
        var (processName, path, ruleId) = ExtractNamedFields(xml);

        return new DefenderEventEntry(
            RecordId: record.RecordId,
            EventId: eventId,
            Kind: kind,
            TimeCreatedUtc: timeUtc,
            Level: level,
            Message: message,
            ProcessName: processName,
            Path: path,
            RuleId: ruleId);
    }

    internal static (string? ProcessName, string? Path, string? RuleId) ExtractNamedFields(string? eventXml)
    {
        if (string.IsNullOrWhiteSpace(eventXml) || eventXml.Length > MaxXmlLength)
        {
            return (null, null, null);
        }

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = true,
            };

            using var stringReader = new StringReader(eventXml);
            using var xmlReader = XmlReader.Create(stringReader, settings);
            var doc = XDocument.Load(xmlReader, LoadOptions.None);

            string? processName = null;
            string? path = null;
            string? ruleId = null;

            foreach (var elem in doc.Descendants())
            {
                if (!string.Equals(elem.Name.LocalName, "Data", StringComparison.Ordinal))
                {
                    continue;
                }

                var name = elem.Attribute("Name")?.Value;
                var value = elem.Value?.Trim();
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(value))
                {
                    continue;
                }

                if (processName is null && name.Equals("Process Name", StringComparison.OrdinalIgnoreCase))
                {
                    processName = value;
                }
                else if (path is null && name.Equals("Path", StringComparison.OrdinalIgnoreCase))
                {
                    path = value;
                }
                else if (ruleId is null
                    && (name.Equals("ID", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("Rule ID", StringComparison.OrdinalIgnoreCase)))
                {
                    ruleId = value;
                }
            }

            return (processName, path, ruleId);
        }
        catch (XmlException)
        {
            return (null, null, null);
        }
    }

    private static DateTimeOffset ToUtcOffset(DateTime? timeCreated, DateTimeOffset fallbackUtc)
    {
        if (timeCreated is null)
        {
            return fallbackUtc;
        }

        var dt = timeCreated.Value;
        return dt.Kind switch
        {
            DateTimeKind.Utc => new DateTimeOffset(dt, TimeSpan.Zero),
            DateTimeKind.Local => new DateTimeOffset(dt).ToUniversalTime(),
            _ => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Local)).ToUniversalTime(),
        };
    }

    private static string SafeGetLevelDisplayName(EventRecord record)
    {
        try
        {
            return record.LevelDisplayName ?? record.Level?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "Unknown";
        }
        catch (Exception ex) when (ex is EventLogException or InvalidOperationException)
        {
            return record.Level?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "Unknown";
        }
    }

    private static string SafeFormatDescription(EventRecord record)
    {
        try
        {
            return record.FormatDescription()?.Trim() ?? string.Empty;
        }
        catch (Exception ex) when (ex is EventLogException or InvalidOperationException)
        {
            return string.Empty;
        }
    }

    private static string? SafeGetXml(EventRecord record)
    {
        try
        {
            return record.ToXml();
        }
        catch (Exception ex) when (ex is EventLogException or InvalidOperationException)
        {
            return null;
        }
    }
}
