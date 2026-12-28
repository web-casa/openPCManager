namespace OpenPCManager.Core.Network;

public sealed record NetworkAdapterInfo(
    string Id,
    string Name,
    string Description,
    string InterfaceType,
    bool IsUp,
    long SpeedBitsPerSecond,
    bool DhcpEnabled,
    IReadOnlyList<string> IPv4Addresses,
    IReadOnlyList<string> IPv6Addresses,
    IReadOnlyList<string> Gateways,
    IReadOnlyList<string> DnsServers);

public sealed record ProxyConfigSnapshot(
    bool ProxyEnabled,
    string? ProxyServer,
    string? ProxyOverride,
    string? AutoConfigUrl,
    bool AutoDetect,
    IReadOnlyList<string> EnvProxyVariables,
    bool HasSuspiciousProxy,
    string? SuspiciousReason);

public sealed record HostsEntry(
    int LineNumber,
    string Address,
    IReadOnlyList<string> Hostnames,
    bool IsSuspicious,
    string? Reason);

public sealed record HostsSnapshot(
    bool Readable,
    int TotalActiveEntries,
    IReadOnlyList<HostsEntry> Entries,
    string? Error,
    int? SuspiciousTotal = null)
{
    public int SuspiciousCount => SuspiciousTotal ?? Entries.Count(e => e.IsSuspicious);
}

public sealed record NetworkConnectionRow(
    string Protocol,
    string LocalAddress,
    int LocalPort,
    string RemoteAddress,
    int RemotePort,
    string State,
    int ProcessId,
    string ProcessName,
    string? ExecutablePath = null,
    DateTime? ProcessStartTimeUtc = null)
{
    public bool IsListening =>
        string.Equals(State, "LISTEN", StringComparison.OrdinalIgnoreCase)
        || Protocol.StartsWith("UDP", StringComparison.OrdinalIgnoreCase);

    public bool IsEstablished =>
        string.Equals(State, "ESTABLISHED", StringComparison.OrdinalIgnoreCase);
}

public sealed record NetworkLocalSnapshot(
    DateTimeOffset CapturedAt,
    IReadOnlyList<NetworkAdapterInfo> Adapters,
    ProxyConfigSnapshot Proxy,
    HostsSnapshot Hosts,
    IReadOnlyList<NetworkConnectionRow> Connections,
    int ListeningCount,
    int EstablishedCount);

public sealed record ConnectivityProbeRequest(
    string TargetHost,
    int TargetPort = 443,
    string? CustomDnsServer = null);

public enum ProbeStepStatus
{
    Ok,
    Warning,
    Failed,
    Skipped,
}

public sealed record ProbeStepResult(
    string Id,
    string Label,
    ProbeStepStatus Status,
    long? LatencyMs,
    string Detail);

public sealed record ConnectivityProbeResult(
    DateTimeOffset ProbedAt,
    string TargetHost,
    int TargetPort,
    string? CustomDnsServer,
    IReadOnlyList<ProbeStepResult> Steps);

public enum NetworkFixKind
{
    FlushDnsCache = 1,
    DisableUserProxy = 2,
    RestoreUserProxy = 3,
}

public sealed record NetworkFixRequest(
    NetworkFixKind Kind,
    string? ExpectedProxyServer = null,
    string? ExpectedAutoConfigUrl = null);

public enum NetworkFixStatus
{
    Succeeded,
    NoChangeNeeded,
    BackupFailed,
    BackupNotFound,
    VerifyFailed,
    Failed,
}

public sealed record NetworkFixResult(
    NetworkFixKind Kind,
    NetworkFixStatus Status,
    string? Detail = null);

public sealed record NetworkProxyBackupRecord(
    DateTimeOffset BackedUpAtUtc,
    bool HadProxyEnable,
    int? ProxyEnable,
    bool HadProxyServer,
    string? ProxyServer,
    bool HadProxyOverride,
    string? ProxyOverride,
    bool HadAutoConfigUrl,
    string? AutoConfigUrl,
    bool HadAutoDetect,
    int? AutoDetect);

public interface INetworkDiagnosticsReader
{
    NetworkLocalSnapshot ReadLocalSnapshot();
    Task<ConnectivityProbeResult> RunConnectivityProbeAsync(ConnectivityProbeRequest request, CancellationToken cancel = default);
}

public interface INetworkRepairService
{
    NetworkFixResult FlushDnsCache();
    NetworkFixResult DisableUserProxy(string? expectedProxyServer, string? expectedAutoConfigUrl);
    NetworkFixResult RestoreUserProxy();
    bool HasUserProxyBackup();
}
