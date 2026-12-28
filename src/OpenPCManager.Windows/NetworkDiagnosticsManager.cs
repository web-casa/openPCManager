using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using DnsClient;
using Microsoft.Win32;
using OpenPCManager.Core.Network;

namespace OpenPCManager.Windows;

/// <summary>
/// Read-only Windows network diagnostics. <see cref="ReadLocalSnapshot"/> is strictly offline;
/// outbound packets are sent only when the user explicitly calls <see cref="RunConnectivityProbeAsync"/>.
/// </summary>
public sealed class NetworkDiagnosticsManager : INetworkDiagnosticsReader
{
    private const string InternetSettingsSubKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int TcpTableOwnerPidAll = 5;
    private const int UdpTableOwnerPid = 1;
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int MaxHostsFileBytes = 2 * 1024 * 1024;
    private const int ErrorInsufficientBuffer = 122;

    private static readonly string[] EnvProxyNames = ["HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY"];

    public NetworkLocalSnapshot ReadLocalSnapshot()
    {
        var adapters = ReadAdapters();
        var proxy = ReadProxyConfig();
        var hosts = ReadHostsFile();
        var connections = ReadConnections();
        var listening = connections.Count(c => c.IsListening);
        var established = connections.Count(c => c.IsEstablished);

        return new NetworkLocalSnapshot(
            DateTimeOffset.Now,
            adapters,
            proxy,
            hosts,
            connections,
            listening,
            established);
    }

    public async Task<ConnectivityProbeResult> RunConnectivityProbeAsync(
        ConnectivityProbeRequest request,
        CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!NetworkPolicy.TryValidateTargetHost(request.TargetHost, out var host))
        {
            throw new ArgumentException("Invalid target host.", nameof(request));
        }

        if (!NetworkPolicy.TryValidatePort(request.TargetPort))
        {
            throw new ArgumentException("Invalid target port.", nameof(request));
        }

        if (!NetworkPolicy.TryValidateDnsServer(request.CustomDnsServer, out var customDnsIp))
        {
            throw new ArgumentException("Invalid custom DNS server.", nameof(request));
        }

        var steps = new List<ProbeStepResult>(4);

        // 1. Default gateway ICMP probe
        var primaryGateway = FindPrimaryIpv4Gateway();
        if (primaryGateway is null)
        {
            steps.Add(new("gateway", "Default Gateway", ProbeStepStatus.Skipped, null, "No active IPv4 default gateway."));
        }
        else
        {
            steps.Add(await ProbeGatewayAsync(primaryGateway, cancel).ConfigureAwait(false));
        }

        // 2. System DNS lookup via DnsClient
        var (sysStep, resolvedIp) = await ProbeDnsAsync("system_dns", "System DNS", host, customDns: null, cancel).ConfigureAwait(false);
        steps.Add(sysStep);

        // 3. Optional custom DNS comparison lookup via DnsClient
        if (customDnsIp is not null)
        {
            var (customStep, customResolvedIp) = await ProbeDnsAsync("custom_dns", $"Custom DNS ({customDnsIp})", host, customDnsIp, cancel).ConfigureAwait(false);
            steps.Add(customStep);
            resolvedIp ??= customResolvedIp;
        }

        // 4. TCP port connectivity probe
        var tcpTarget = resolvedIp?.ToString() ?? host;
        steps.Add(await ProbeTcpAsync(tcpTarget, request.TargetPort, cancel).ConfigureAwait(false));

        return new ConnectivityProbeResult(
            DateTimeOffset.Now,
            host,
            request.TargetPort,
            customDnsIp?.ToString(),
            steps);
    }

    private static List<NetworkAdapterInfo> ReadAdapters()
    {
        var list = new List<NetworkAdapterInfo>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                // Skip disconnected Windows NDIS lightweight filter layers (QoS/WFP/etc.) that duplicate real NICs.
                if (ni.OperationalStatus != OperationalStatus.Up
                    && (ni.Description.Contains("Packet Scheduler", StringComparison.OrdinalIgnoreCase)
                        || ni.Description.Contains("LightWeight Filter", StringComparison.OrdinalIgnoreCase)
                        || ni.Description.Contains("WFP Native MAC Layer", StringComparison.OrdinalIgnoreCase)
                        || ni.Description.Contains("Npcap Packet Driver", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                IPInterfaceProperties? props = null;
                try
                {
                    props = ni.GetIPProperties();
                }
                catch (NetworkInformationException)
                {
                    continue;
                }

                var ipv4 = props.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.Address.ToString())
                    .ToList();
                var ipv6 = props.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal)
                    .Select(a => a.Address.ToString())
                    .ToList();
                var gateways = props.GatewayAddresses
                    .Select(g => g.Address.ToString())
                    .Where(g => g is not "0.0.0.0" and not "::")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var dns = props.DnsAddresses
                    .Select(d => d.ToString())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var dhcpEnabled = false;
                try
                {
                    var v4Props = props.GetIPv4Properties();
                    dhcpEnabled = v4Props?.IsDhcpEnabled ?? false;
                }
                catch (NetworkInformationException)
                {
                }

                list.Add(new NetworkAdapterInfo(
                    ni.Id,
                    ni.Name,
                    ni.Description,
                    ni.NetworkInterfaceType.ToString(),
                    ni.OperationalStatus == OperationalStatus.Up,
                    ni.Speed > 0 ? ni.Speed : 0,
                    dhcpEnabled,
                    ipv4,
                    ipv6,
                    gateways,
                    dns));
            }
        }
        catch (NetworkInformationException)
        {
        }

        return list
            .OrderByDescending(a => a.IsUp)
            .ThenByDescending(a => a.Gateways.Count > 0)
            .ThenByDescending(a => a.SpeedBitsPerSecond)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static ProxyConfigSnapshot ReadProxyConfig()
    {
        var enabled = false;
        string? server = null;
        string? bypass = null;
        string? pac = null;
        var autoDetect = false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsSubKey, writable: false);
            if (key is not null)
            {
                enabled = key.GetValue("ProxyEnable") is int i && i != 0;
                server = key.GetValue("ProxyServer") as string;
                bypass = key.GetValue("ProxyOverride") as string;
                pac = key.GetValue("AutoConfigURL") as string;
                autoDetect = key.GetValue("AutoDetect") is int ad && ad != 0;
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
        }

        var envVars = EnvProxyNames
            .Where(name => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)))
            .ToList();

        var (suspicious, reason) = NetworkPolicy.EvaluateProxy(enabled, server, pac);
        return new ProxyConfigSnapshot(enabled, server, bypass, pac, autoDetect, envVars, suspicious, reason);
    }

    private static HostsSnapshot ReadHostsFile()
    {
        var path = Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
        try
        {
            if (FileCleaner.HasReparsePointOnPath(path))
            {
                return new HostsSnapshot(false, 0, [], "Hosts path contains a reparse point.");
            }

            if (!File.Exists(path))
            {
                return new HostsSnapshot(true, 0, [], null);
            }

            var info = new FileInfo(path);
            if (info.Length > MaxHostsFileBytes)
            {
                return new HostsSnapshot(false, 0, [], "Hosts file exceeds maximum read size.");
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return NetworkPolicy.ParseHostsContent(reader.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new HostsSnapshot(false, 0, [], e.Message);
        }
    }

    private static IPAddress? FindPrimaryIpv4Gateway()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                var gw = ni.GetIPProperties().GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                if (gw is not null)
                {
                    return gw;
                }
            }
        }
        catch (NetworkInformationException)
        {
        }

        return null;
    }

    private static async Task<ProbeStepResult> ProbeGatewayAsync(IPAddress gateway, CancellationToken cancel)
    {
        try
        {
            cancel.ThrowIfCancellationRequested();
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(gateway, 2500).ConfigureAwait(false);
            return reply.Status == IPStatus.Success
                ? new("gateway", "Default Gateway", ProbeStepStatus.Ok, reply.RoundtripTime, $"{gateway} ({reply.RoundtripTime} ms)")
                : new("gateway", "Default Gateway", ProbeStepStatus.Warning, null, $"{gateway}: {reply.Status}");
        }
        catch (PingException ex)
        {
            return new("gateway", "Default Gateway", ProbeStepStatus.Failed, null, $"{gateway}: {ex.Message}");
        }
    }

    private static async Task<(ProbeStepResult Step, IPAddress? FirstIp)> ProbeDnsAsync(
        string id, string label, string host, IPAddress? customDns, CancellationToken cancel)
    {
        if (IPAddress.TryParse(host, out var literalIp))
        {
            return (new(id, label, ProbeStepStatus.Skipped, null, $"Literal IP {literalIp}."), literalIp);
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var options = customDns is not null
                ? new LookupClientOptions(customDns)
                {
                    Timeout = TimeSpan.FromSeconds(3),
                    Retries = 1,
                    UseCache = false,
                    ThrowDnsErrors = false,
                }
                : new LookupClientOptions
                {
                    Timeout = TimeSpan.FromSeconds(3),
                    Retries = 1,
                    UseCache = false,
                    ThrowDnsErrors = false,
                };

            var client = new LookupClient(options);
            var response = await client.QueryAsync(host, QueryType.A, cancellationToken: cancel).ConfigureAwait(false);
            var addresses = response.Answers.ARecords().Select(r => r.Address).ToList();
            if (addresses.Count == 0 && !response.HasError)
            {
                var v6 = await client.QueryAsync(host, QueryType.AAAA, cancellationToken: cancel).ConfigureAwait(false);
                addresses = v6.Answers.AaaaRecords().Select(r => r.Address).ToList();
            }

            sw.Stop();
            if (response.HasError)
            {
                return (new(id, label, ProbeStepStatus.Failed, sw.ElapsedMilliseconds, response.ErrorMessage), null);
            }

            if (addresses.Count == 0)
            {
                return (new(id, label, ProbeStepStatus.Warning, sw.ElapsedMilliseconds, "No A/AAAA records returned."), null);
            }

            var preview = string.Join(", ", addresses.Take(3).Select(a => a.ToString()));
            if (addresses.Count > 3)
            {
                preview += $" (+{addresses.Count - 3})";
            }

            return (new(id, label, ProbeStepStatus.Ok, sw.ElapsedMilliseconds, preview), addresses[0]);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is DnsResponseException or SocketException or TimeoutException or OperationCanceledException)
        {
            sw.Stop();
            return (new(id, label, ProbeStepStatus.Failed, sw.ElapsedMilliseconds, ex.Message), null);
        }
    }

    private static async Task<ProbeStepResult> ProbeTcpAsync(string target, int port, CancellationToken cancel)
    {
        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(3500));
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(target, port, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            return new("tcp_connect", $"TCP {port}", ProbeStepStatus.Ok, sw.ElapsedMilliseconds, $"{target}:{port} ({sw.ElapsedMilliseconds} ms)");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new("tcp_connect", $"TCP {port}", ProbeStepStatus.Failed, sw.ElapsedMilliseconds, $"{target}:{port} timeout");
        }
        catch (SocketException ex)
        {
            sw.Stop();
            return new("tcp_connect", $"TCP {port}", ProbeStepStatus.Failed, sw.ElapsedMilliseconds, $"{target}:{port}: {ex.SocketErrorCode}");
        }
    }

    private sealed record ProcessSnapshotEntry(string Name, string? ExecutablePath, DateTime? StartTimeUtc);

    private static List<NetworkConnectionRow> ReadConnections()
    {
        var procs = SnapshotProcesses();
        var rows = new List<NetworkConnectionRow>();
        ReadTcpV4(rows, procs);
        ReadTcpV6(rows, procs);
        ReadUdpV4(rows, procs);
        ReadUdpV6(rows, procs);

        return rows
            .OrderByDescending(r => r.IsEstablished)
            .ThenByDescending(r => r.IsListening)
            .ThenBy(r => r.Protocol, StringComparer.Ordinal)
            .ThenBy(r => r.LocalPort)
            .ThenBy(r => r.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static Dictionary<int, ProcessSnapshotEntry> SnapshotProcesses()
    {
        var map = new Dictionary<int, ProcessSnapshotEntry>
        {
            [0] = new("System Idle", null, null),
            [4] = new("System", null, null),
        };
        Process[]? procs = null;
        try
        {
            procs = Process.GetProcesses();
            foreach (var p in procs)
            {
                try
                {
                    var pid = p.Id;
                    var name = p.ProcessName;
                    DateTime? startTimeUtc = null;
                    try
                    {
                        startTimeUtc = p.StartTime.ToUniversalTime();
                    }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                    }

                    var exePath = ProcessManager.TryReadExecutablePath(pid);
                    map[pid] = new(name, exePath, startTimeUtc);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            if (procs is not null)
            {
                foreach (var p in procs)
                {
                    p.Dispose();
                }
            }
        }

        return map;
    }

    private static NetworkConnectionRow BuildConnectionRow(
        string protocol, string localAddr, int localPort, string remoteAddr, int remotePort, string state,
        int pid, Dictionary<int, ProcessSnapshotEntry> procs)
    {
        if (procs.TryGetValue(pid, out var info) && !string.IsNullOrWhiteSpace(info.Name))
        {
            return new(protocol, localAddr, localPort, remoteAddr, remotePort, state, pid, info.Name, info.ExecutablePath, info.StartTimeUtc);
        }

        return new(protocol, localAddr, localPort, remoteAddr, remotePort, state, pid, $"PID {pid}", null, null);
    }

    private static void ReadTcpV4(List<NetworkConnectionRow> rows, Dictionary<int, ProcessSnapshotEntry> procs)
    {
        var buffer = QueryTable((IntPtr ptr, ref int size) => GetExtendedTcpTable(ptr, ref size, true, AfInet, TcpTableOwnerPidAll, 0));
        if (buffer.Length < 4)
        {
            return;
        }

        var count = BitConverter.ToInt32(buffer, 0);
        const int rowSize = 24; // 6 * uint32
        for (var i = 0; i < count; i++)
        {
            var offset = 4 + i * rowSize;
            if (offset + rowSize > buffer.Length)
            {
                break;
            }

            var state = TcpStateName(BitConverter.ToUInt32(buffer, offset));
            var localAddr = new IPAddress(buffer.AsSpan(offset + 4, 4)).ToString();
            var localPort = DecodeNetworkPort(buffer, offset + 8);
            var remoteAddr = new IPAddress(buffer.AsSpan(offset + 12, 4)).ToString();
            var remotePort = DecodeNetworkPort(buffer, offset + 16);
            var pid = unchecked((int)BitConverter.ToUInt32(buffer, offset + 20));
            rows.Add(BuildConnectionRow("TCP", localAddr, localPort, remoteAddr, remotePort, state, pid, procs));
        }
    }

    private static void ReadTcpV6(List<NetworkConnectionRow> rows, Dictionary<int, ProcessSnapshotEntry> procs)
    {
        var buffer = QueryTable((IntPtr ptr, ref int size) => GetExtendedTcpTable(ptr, ref size, true, AfInet6, TcpTableOwnerPidAll, 0));
        if (buffer.Length < 4)
        {
            return;
        }

        var count = BitConverter.ToInt32(buffer, 0);
        const int rowSize = 56; // 16+4+4 + 16+4+4 + 4 + 4
        for (var i = 0; i < count; i++)
        {
            var offset = 4 + i * rowSize;
            if (offset + rowSize > buffer.Length)
            {
                break;
            }

            var localAddr = new IPAddress(buffer.AsSpan(offset, 16), BitConverter.ToUInt32(buffer, offset + 16)).ToString();
            var localPort = DecodeNetworkPort(buffer, offset + 20);
            var remoteAddr = new IPAddress(buffer.AsSpan(offset + 24, 16), BitConverter.ToUInt32(buffer, offset + 40)).ToString();
            var remotePort = DecodeNetworkPort(buffer, offset + 44);
            var state = TcpStateName(BitConverter.ToUInt32(buffer, offset + 48));
            var pid = unchecked((int)BitConverter.ToUInt32(buffer, offset + 52));
            rows.Add(BuildConnectionRow("TCPv6", localAddr, localPort, remoteAddr, remotePort, state, pid, procs));
        }
    }

    private static void ReadUdpV4(List<NetworkConnectionRow> rows, Dictionary<int, ProcessSnapshotEntry> procs)
    {
        var buffer = QueryTable((IntPtr ptr, ref int size) => GetExtendedUdpTable(ptr, ref size, true, AfInet, UdpTableOwnerPid, 0));
        if (buffer.Length < 4)
        {
            return;
        }

        var count = BitConverter.ToInt32(buffer, 0);
        const int rowSize = 12; // addr + port + pid
        for (var i = 0; i < count; i++)
        {
            var offset = 4 + i * rowSize;
            if (offset + rowSize > buffer.Length)
            {
                break;
            }

            var localAddr = new IPAddress(buffer.AsSpan(offset, 4)).ToString();
            var localPort = DecodeNetworkPort(buffer, offset + 4);
            var pid = unchecked((int)BitConverter.ToUInt32(buffer, offset + 8));
            rows.Add(BuildConnectionRow("UDP", localAddr, localPort, "*", 0, "UDP", pid, procs));
        }
    }

    private static void ReadUdpV6(List<NetworkConnectionRow> rows, Dictionary<int, ProcessSnapshotEntry> procs)
    {
        var buffer = QueryTable((IntPtr ptr, ref int size) => GetExtendedUdpTable(ptr, ref size, true, AfInet6, UdpTableOwnerPid, 0));
        if (buffer.Length < 4)
        {
            return;
        }

        var count = BitConverter.ToInt32(buffer, 0);
        const int rowSize = 28; // 16 + 4 + 4 + 4
        for (var i = 0; i < count; i++)
        {
            var offset = 4 + i * rowSize;
            if (offset + rowSize > buffer.Length)
            {
                break;
            }

            var localAddr = new IPAddress(buffer.AsSpan(offset, 16), BitConverter.ToUInt32(buffer, offset + 16)).ToString();
            var localPort = DecodeNetworkPort(buffer, offset + 20);
            var pid = unchecked((int)BitConverter.ToUInt32(buffer, offset + 24));
            rows.Add(BuildConnectionRow("UDPv6", localAddr, localPort, "*", 0, "UDP", pid, procs));
        }
    }

    private delegate uint TableQuery(IntPtr table, ref int size);

    private static byte[] QueryTable(TableQuery query)
    {
        var size = 0;
        var res = query(IntPtr.Zero, ref size);
        if (res != ErrorInsufficientBuffer && res != 0)
        {
            return [];
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (size <= 4 || size > 64 * 1024 * 1024)
            {
                return [];
            }

            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                res = query(ptr, ref size);
                if (res == 0)
                {
                    var buffer = new byte[size];
                    Marshal.Copy(ptr, buffer, 0, size);
                    return buffer;
                }

                if (res != ErrorInsufficientBuffer)
                {
                    return [];
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        return [];
    }

    private static int DecodeNetworkPort(byte[] buffer, int offset) =>
        (buffer[offset] << 8) | buffer[offset + 1];

    private static string TcpStateName(uint state) => state switch
    {
        1 => "CLOSED",
        2 => "LISTEN",
        3 => "SYN_SENT",
        4 => "SYN_RCVD",
        5 => "ESTABLISHED",
        6 => "FIN_WAIT1",
        7 => "FIN_WAIT2",
        8 => "CLOSE_WAIT",
        9 => "CLOSING",
        10 => "LAST_ACK",
        11 => "TIME_WAIT",
        12 => "DELETE_TCB",
        _ => state.ToString(),
    };

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, [MarshalAs(UnmanagedType.Bool)] bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr pUdpTable, ref int pdwSize, [MarshalAs(UnmanagedType.Bool)] bool bOrder, int ulAf, int tableClass, uint reserved);
}
