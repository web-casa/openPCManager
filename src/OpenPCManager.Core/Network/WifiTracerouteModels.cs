using System.Net;
using System.Net.Sockets;

namespace OpenPCManager.Core.Network;

/// <summary>Read-only Wi-Fi interface snapshot from the Windows Native Wifi API.</summary>
public sealed record WifiInterfaceInfo(
    Guid InterfaceGuid,
    string Description,
    string State,
    bool IsConnected,
    string? Ssid,
    string? Bssid,
    int? SignalQualityPercent,
    int? RssiDbm,
    uint? ChannelFrequencyKhz,
    int? Channel,
    string? Band);

/// <summary>One hop recorded during a bounded ICMP traceroute.</summary>
public sealed record TracerouteHop(
    int Ttl,
    string? Address,
    long? RoundTripMs,
    string Status,
    bool TimedOut);

/// <summary>Result of an explicit opt-in bounded ICMP traceroute.</summary>
public sealed record TracerouteResult(
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    string TargetHost,
    bool ReachedTarget,
    IReadOnlyList<TracerouteHop> Hops,
    string? Error = null);

/// <summary>Pure Wi-Fi channel and frequency conversion helpers.</summary>
public static class WifiChannelHelper
{
    /// <summary>Converts a center frequency in kHz (e.g. 2437000, 5180000, 6135000) to Wi-Fi channel number and band label.</summary>
    public static (int? Channel, string? Band) FromFrequencyKhz(uint? frequencyKhz)
    {
        if (frequencyKhz is null or 0)
        {
            return (null, null);
        }

        var mhz = frequencyKhz.Value / 1000.0;
        // Guard against non-integer kHz offsets outside standard 1 MHz spacing.
        if (frequencyKhz.Value % 1000 != 0)
        {
            return (null, null);
        }

        var intMhz = (int)mhz;

        // 2.4 GHz ISM band: channels 1-13 (2412-2472 MHz, 5 MHz steps) and channel 14 (2484 MHz).
        if (intMhz == 2484)
        {
            return (14, "2.4 GHz");
        }

        if (intMhz is >= 2412 and <= 2472 && (intMhz - 2407) % 5 == 0)
        {
            return ((intMhz - 2407) / 5, "2.4 GHz");
        }

        // 5 GHz band: UNII-1 through UNII-4 (5160-5895 MHz, 5 MHz steps).
        if (intMhz is >= 5160 and <= 5895 && (intMhz - 5000) % 5 == 0)
        {
            return ((intMhz - 5000) / 5, "5 GHz");
        }

        // 6 GHz band: channel 2 (5935 MHz) and channels 1-233 (5955-7115 MHz, 5 MHz steps).
        if (intMhz == 5935)
        {
            return (2, "6 GHz");
        }

        if (intMhz is >= 5955 and <= 7115 && (intMhz - 5950) % 5 == 0)
        {
            return ((intMhz - 5950) / 5, "6 GHz");
        }

        return (null, null);
    }

    /// <summary>Formats a 6-byte MAC address span as colon-separated uppercase hexadecimal.</summary>
    public static string? FormatBssid(ReadOnlySpan<byte> macBytes)
    {
        if (macBytes.Length != 6)
        {
            return null;
        }

        var allZero = true;
        foreach (var b in macBytes)
        {
            if (b != 0)
            {
                allZero = false;
                break;
            }
        }

        if (allZero)
        {
            return null;
        }

        return $"{macBytes[0]:X2}:{macBytes[1]:X2}:{macBytes[2]:X2}:{macBytes[3]:X2}:{macBytes[4]:X2}:{macBytes[5]:X2}";
    }
}

/// <summary>Strict target validation and bounds policy for ICMP traceroute.</summary>
public static class TracerouteHostPolicy
{
    public const int MinMaxHops = 1;
    public const int MaxMaxHops = 20;
    public const int DefaultMaxHops = 15;
    public const int MinTimeoutMs = 200;
    public const int MaxTimeoutMs = 5000;
    public const int DefaultTimeoutMs = 1500;

    /// <summary>
    /// Validates that <paramref name="host"/> is a strict ASCII hostname, dotted-quad IPv4 address,
    /// or IPv6 address. Rejects whitespace, non-ASCII characters, control characters, shell
    /// metacharacters, leading/trailing hyphens or dots, zone IDs, and wildcard/broadcast addresses.
    /// </summary>
    public static bool IsValidHost(string? host)
    {
        if (string.IsNullOrEmpty(host) || host.Length > 253)
        {
            return false;
        }

        if (host[0] is '-' or '.' || host[^1] is '-' or '.')
        {
            return false;
        }

        foreach (var c in host)
        {
            if (c > 127 || char.IsControl(c) || char.IsWhiteSpace(c))
            {
                return false;
            }

            // Strict allowlist for ASCII hostnames + IPv6 colons only.
            var allowed = (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c is '-' or '.' or ':';
            if (!allowed)
            {
                return false;
            }
        }

        if (host.Contains(':'))
        {
            if (!IPAddress.TryParse(host, out var ipv6) || ipv6.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return false;
            }

            return !ipv6.Equals(IPAddress.IPv6Any);
        }

        // Check dotted-quad IPv4 explicitly to avoid accepting integer shorthand such as "2130706433".
        var labels = host.Split('.');
        if (labels.Length == 4 && labels.All(IsAsciiDigitsOnly))
        {
            if (!IPAddress.TryParse(host, out var ipv4) || ipv4.AddressFamily != AddressFamily.InterNetwork)
            {
                return false;
            }

            // Reject leading zeros on multi-digit octets (ambiguous octal interpretation).
            foreach (var label in labels)
            {
                if (label.Length > 1 && label[0] == '0')
                {
                    return false;
                }
            }

            return !ipv4.Equals(IPAddress.Any)
                && !ipv4.Equals(IPAddress.Broadcast)
                && !ipv4.Equals(IPAddress.None);
        }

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
        }

        // Reject purely numeric last label (blocks integer IPs and invalid numeric TLDs like 999.999.999.999).
        if (IsAsciiDigitsOnly(labels[^1]))
        {
            return false;
        }

        return true;
    }

    public static int ClampMaxHops(int maxHops) => Math.Clamp(maxHops, MinMaxHops, MaxMaxHops);

    public static int ClampTimeoutMs(int timeoutMs) => Math.Clamp(timeoutMs, MinTimeoutMs, MaxTimeoutMs);

    private static bool IsAsciiDigitsOnly(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (var c in value)
        {
            if (c < '0' || c > '9')
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Read-only Wi-Fi interface reader and explicit opt-in bounded ICMP traceroute service.</summary>
public interface IWifiTracerouteReader
{
    IReadOnlyList<WifiInterfaceInfo> ReadWifiInterfaces();

    Task<TracerouteResult> RunTracerouteAsync(
        string host,
        int maxHops = TracerouteHostPolicy.DefaultMaxHops,
        int timeoutMs = TracerouteHostPolicy.DefaultTimeoutMs,
        CancellationToken cancel = default);
}
