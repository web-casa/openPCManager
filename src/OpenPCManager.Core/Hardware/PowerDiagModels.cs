namespace OpenPCManager.Core.Hardware;

/// <summary>Read-only summary of a Windows power scheme.</summary>
public sealed record PowerSchemeInfo(
    Guid SchemeGuid,
    string FriendlyName,
    bool IsActive);

/// <summary>Parsed sleep state entry reported by <c>powercfg.exe /a</c>.</summary>
public sealed record SleepStateInfo(
    string Name,
    bool Available,
    string? UnavailableReason = null);

/// <summary>Read-only snapshot of active power scheme, last wake source, and supported sleep states.</summary>
public sealed record PowerDiagnosticsSnapshot(
    DateTimeOffset ReadAtUtc,
    PowerSchemeInfo? ActiveScheme,
    bool ActiveSchemeReadable,
    IReadOnlyList<string> LastWakeLines,
    string? LastWakeRaw,
    bool LastWakeReadable,
    IReadOnlyList<SleepStateInfo> SleepStates,
    string? SleepStatesRaw,
    bool SleepStatesReadable,
    string? Error = null);

/// <summary>Read-only power diagnostics reader.</summary>
public interface IPowerDiagReader
{
    Task<PowerDiagnosticsSnapshot> ReadAsync(CancellationToken cancel = default);
}
