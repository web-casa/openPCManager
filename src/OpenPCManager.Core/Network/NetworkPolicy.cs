using System.Net;
using System.Net.Sockets;

namespace OpenPCManager.Core.Network;

/// <summary>Validation and classification rules for offline network diagnostics and safe user-level fixes.</summary>
public static class NetworkPolicy
{
    public const string DefaultProbeHost = "www.msftconnecttest.com";
    public const int DefaultProbePort = 443;
    public const int MaxHostsEntries = 500;

    private static readonly string[] CriticalDomains =
    [
        "windowsupdate.com",
        "update.microsoft.com",
        "defender.microsoft.com",
        "microsoft.com",
        "msftconnecttest.com",
        "github.com",
        "api.github.com",
        "virustotal.com",
        "huorong.cn",
        "kaspersky.com",
        "eset.com",
        "malwarebytes.com",
    ];

    public static bool TryValidateTargetHost(string? raw, out string host)
    {
        host = "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim().TrimEnd('.');
        if (trimmed.Length is 0 or > 253)
        {
            return false;
        }

        if (trimmed.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '/' or '\\' or '?' or '#' or '@'))
        {
            return false;
        }

        if (IPAddress.TryParse(trimmed, out var ip))
        {
            if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast) || ip.Equals(IPAddress.None))
            {
                return false;
            }

            host = ip.ToString();
            return true;
        }

        if (trimmed.Contains(':'))
        {
            return false;
        }

        var labels = trimmed.Split('.');
        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63)
            {
                return false;
            }

            if (label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            if (!label.All(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-'))
            {
                return false;
            }
        }

        host = trimmed.ToLowerInvariant();
        return true;
    }

    public static bool TryValidatePort(int port) => port is >= 1 and <= 65535;

    public static bool TryValidateDnsServer(string? raw, out IPAddress? ip)
    {
        ip = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var trimmed = raw.Trim();
        if (!IPAddress.TryParse(trimmed, out var parsed))
        {
            return false;
        }

        if (parsed.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6))
        {
            return false;
        }

        if (parsed.Equals(IPAddress.Any) || parsed.Equals(IPAddress.IPv6Any)
            || parsed.Equals(IPAddress.None) || parsed.Equals(IPAddress.Broadcast))
        {
            return false;
        }

        ip = parsed;
        return true;
    }

    public static bool IsValidRequest(NetworkFixRequest? request)
    {
        if (request is null || !Enum.IsDefined(request.Kind))
        {
            return false;
        }

        if (request.Kind is NetworkFixKind.FlushDnsCache or NetworkFixKind.RestoreUserProxy)
        {
            return request.ExpectedProxyServer is null && request.ExpectedAutoConfigUrl is null;
        }

        return (request.ExpectedProxyServer?.Length ?? 0) <= 1024
            && (request.ExpectedAutoConfigUrl?.Length ?? 0) <= 1024;
    }

    public static HostsSnapshot ParseHostsContent(string content)
    {
        if (content is null)
        {
            return new HostsSnapshot(false, 0, [], "Empty hosts content.");
        }

        var entries = new List<HostsEntry>();
        var total = 0;
        var suspiciousTotal = 0;
        var lines = content.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var rawLine = lines[i].TrimEnd('\r');
            var commentIdx = rawLine.IndexOf('#');
            var active = (commentIdx >= 0 ? rawLine[..commentIdx] : rawLine).Trim();
            if (active.Length == 0)
            {
                continue;
            }

            var tokens = active.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
            {
                continue;
            }

            var address = tokens[0];
            if (!IPAddress.TryParse(address, out _))
            {
                continue;
            }

            var hostnames = tokens[1..];
            total++;

            var (suspicious, reason) = CheckSuspiciousHostsEntry(hostnames);
            if (suspicious)
            {
                suspiciousTotal++;
            }

            if (entries.Count < MaxHostsEntries)
            {
                entries.Add(new HostsEntry(i + 1, address, hostnames, suspicious, reason));
            }
        }

        return new HostsSnapshot(true, total, entries, null, suspiciousTotal);
    }

    private static (bool IsSuspicious, string? Reason) CheckSuspiciousHostsEntry(IReadOnlyList<string> hostnames)
    {
        foreach (var raw in hostnames)
        {
            var name = raw.Trim().TrimEnd('.').ToLowerInvariant();
            foreach (var domain in CriticalDomains)
            {
                if (name == domain || name.EndsWith("." + domain, StringComparison.Ordinal))
                {
                    return (true, $"Redirects critical domain '{domain}'.");
                }
            }
        }

        return (false, null);
    }

    public static bool IsVirtualOrInactiveNoise(NetworkAdapterInfo adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        if (adapter.IsUp || adapter.Gateways.Count > 0 || adapter.IPv4Addresses.Count > 0)
        {
            return false;
        }

        return adapter.Name.Contains("6to4", StringComparison.OrdinalIgnoreCase)
            || adapter.Name.Contains("Teredo", StringComparison.OrdinalIgnoreCase)
            || adapter.Name.Contains("ISATAP", StringComparison.OrdinalIgnoreCase)
            || adapter.Name.Contains("Kernel Debugger", StringComparison.OrdinalIgnoreCase)
            || adapter.Name.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase)
            || adapter.Description.Contains("6to4", StringComparison.OrdinalIgnoreCase)
            || adapter.Description.Contains("Teredo", StringComparison.OrdinalIgnoreCase)
            || adapter.Description.Contains("ISATAP", StringComparison.OrdinalIgnoreCase)
            || adapter.Description.Contains("Kernel Debug", StringComparison.OrdinalIgnoreCase)
            || adapter.Description.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase)
            || (adapter.IPv6Addresses.Count == 0 && adapter.DnsServers.Count == 0);
    }

    public static (bool HasSuspicious, string? Reason) EvaluateProxy(bool enabled, string? server, string? autoConfigUrl)
    {
        var pac = autoConfigUrl?.Trim();
        if (!string.IsNullOrEmpty(pac))
        {
            return (true, "AutoConfigURL (PAC)");
        }

        if (!enabled)
        {
            return (false, null);
        }

        var trimmed = server?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            return (true, "EmptyProxyServer");
        }

        if (trimmed.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("localhost", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("[::1]", StringComparison.OrdinalIgnoreCase))
        {
            return (true, "LoopbackProxy");
        }

        return (false, null);
    }
}
