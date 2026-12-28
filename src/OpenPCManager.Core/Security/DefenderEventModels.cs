namespace OpenPCManager.Core.Security;

/// <summary>Microsoft Defender Operational event IDs tracked by openPCManager.</summary>
public enum DefenderEventKind
{
    Other = 0,
    AsrBlock = 1121,
    AsrAudit = 1122,
    CfaBlock = 1123,
    CfaAudit = 1124,
    ConfigChange = 5007,
}

/// <summary>One parsed event from the Microsoft Defender Operational event log.</summary>
public sealed record DefenderEventEntry(
    long? RecordId,
    int EventId,
    DefenderEventKind Kind,
    DateTimeOffset TimeCreatedUtc,
    string Level,
    string Message,
    string? ProcessName = null,
    string? Path = null,
    string? RuleId = null);

/// <summary>Bounded read-only snapshot of recent Microsoft Defender Operational events.</summary>
public sealed record DefenderEventLogSnapshot(
    bool IsAvailable,
    bool AccessDenied,
    IReadOnlyList<DefenderEventEntry> Events,
    DateTimeOffset ReadAtUtc,
    string? UnavailableReason = null,
    bool Truncated = false)
{
    public int TotalCount => Events.Count;
    public int AsrBlockCount => Events.Count(e => e.Kind == DefenderEventKind.AsrBlock);
    public int AsrAuditCount => Events.Count(e => e.Kind == DefenderEventKind.AsrAudit);
    public int CfaBlockCount => Events.Count(e => e.Kind == DefenderEventKind.CfaBlock);
    public int CfaAuditCount => Events.Count(e => e.Kind == DefenderEventKind.CfaAudit);
    public int ConfigChangeCount => Events.Count(e => e.Kind == DefenderEventKind.ConfigChange);
}

/// <summary>Pure event ID mapping and metadata constants for Defender Operational events.</summary>
public static class DefenderEventClassifier
{
    public const string OperationalLogName = "Microsoft-Windows-Windows Defender/Operational";
    public const int DefaultMaxEvents = 100;
    public const int HardMaxEvents = 1000;

    public static IReadOnlyList<int> TrackedEventIds { get; } = [1121, 1122, 1123, 1124, 5007];

    public static DefenderEventKind FromEventId(int eventId) => eventId switch
    {
        1121 => DefenderEventKind.AsrBlock,
        1122 => DefenderEventKind.AsrAudit,
        1123 => DefenderEventKind.CfaBlock,
        1124 => DefenderEventKind.CfaAudit,
        5007 => DefenderEventKind.ConfigChange,
        _ => DefenderEventKind.Other,
    };

    public static bool IsTrackedEventId(int eventId) => FromEventId(eventId) != DefenderEventKind.Other;

    public static string BuildXPathQuery() =>
        "*[System[(EventID=1121 or EventID=1122 or EventID=1123 or EventID=1124 or EventID=5007)]]";
}

/// <summary>Read-only reader for the Microsoft Defender Operational event log.</summary>
public interface IDefenderEventLogReader
{
    Task<DefenderEventLogSnapshot> ReadRecentAsync(
        int maxEvents = DefenderEventClassifier.DefaultMaxEvents,
        CancellationToken cancel = default);
}
