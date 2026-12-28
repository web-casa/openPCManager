using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using OpenPCManager.Core.Network;

namespace OpenPCManager.Windows;

/// <summary>
/// Read-only Wi-Fi interface reader backed by <c>wlanapi.dll</c> plus an explicit opt-in,
/// bounded ICMP <see cref="Ping"/> traceroute. Calling <see cref="ReadWifiInterfaces"/> performs
/// zero network traffic.
/// </summary>
public sealed class WifiTracerouteReader : IWifiTracerouteReader
{
    private const uint ErrorSuccess = 0;
    private const uint ErrorServiceNotActive = 1062;
    private const uint WlanIntfOpcodeCurrentConnection = 7;
    private const uint WlanIntfOpcodeChannelNumber = 8;
    private const uint WlanIntfOpcodeRssi = 0x10000102;
    private const uint Dot11BssTypeInfrastructure = 1;
    private const int WlanInterfaceStateConnected = 1;

    private static readonly byte[] ProbePayload = new byte[32];
    private readonly TimeProvider _clock;

    public WifiTracerouteReader(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    public IReadOnlyList<WifiInterfaceInfo> ReadWifiInterfaces()
    {
        var clientHandle = IntPtr.Zero;
        var listPtr = IntPtr.Zero;

        try
        {
            var openResult = WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle);
            if (openResult != ErrorSuccess || clientHandle == IntPtr.Zero)
            {
                return [];
            }

            var enumResult = WlanEnumInterfaces(clientHandle, IntPtr.Zero, out listPtr);
            if (enumResult != ErrorSuccess || listPtr == IntPtr.Zero)
            {
                return [];
            }

            var count = Marshal.ReadInt32(listPtr, 0);
            if (count <= 0 || count > 128)
            {
                return [];
            }

            var itemSize = Marshal.SizeOf<WlanInterfaceInfoNative>();
            var results = new List<WifiInterfaceInfo>(count);
            // WLAN_INTERFACE_INFO_LIST starts with dwNumberOfItems (4) + dwIndex (4) = offset 8.
            var cursor = IntPtr.Add(listPtr, 8);

            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WlanInterfaceInfoNative>(cursor);
                cursor = IntPtr.Add(cursor, itemSize);

                var guid = info.InterfaceGuid;
                var description = (info.InterfaceDescription ?? string.Empty).Trim();
                var isConnected = info.State == WlanInterfaceStateConnected;
                var stateName = FormatInterfaceState(info.State);

                string? ssid = null;
                string? bssid = null;
                int? signalQuality = null;
                int? rssiDbm = null;
                uint? freqKhz = null;
                int? channel = null;
                string? band = null;

                if (isConnected)
                {
                    ReadConnectionDetails(
                        clientHandle,
                        ref guid,
                        out ssid,
                        out bssid,
                        out signalQuality,
                        out rssiDbm,
                        out freqKhz,
                        out channel,
                        out band);
                }

                results.Add(new WifiInterfaceInfo(
                    InterfaceGuid: guid,
                    Description: description,
                    State: stateName,
                    IsConnected: isConnected,
                    Ssid: ssid,
                    Bssid: bssid,
                    SignalQualityPercent: signalQuality,
                    RssiDbm: rssiDbm,
                    ChannelFrequencyKhz: freqKhz,
                    Channel: channel,
                    Band: band));
            }

            return results;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ExternalException or PlatformNotSupportedException)
        {
            return [];
        }
        finally
        {
            if (listPtr != IntPtr.Zero)
            {
                WlanFreeMemory(listPtr);
            }

            if (clientHandle != IntPtr.Zero)
            {
                WlanCloseHandle(clientHandle, IntPtr.Zero);
            }
        }
    }

    public async Task<TracerouteResult> RunTracerouteAsync(
        string host,
        int maxHops = TracerouteHostPolicy.DefaultMaxHops,
        int timeoutMs = TracerouteHostPolicy.DefaultTimeoutMs,
        CancellationToken cancel = default)
    {
        if (!TracerouteHostPolicy.IsValidHost(host))
        {
            throw new ArgumentException("Invalid traceroute target host.", nameof(host));
        }

        cancel.ThrowIfCancellationRequested();

        var clampedHops = TracerouteHostPolicy.ClampMaxHops(maxHops);
        var clampedTimeout = TracerouteHostPolicy.ClampTimeoutMs(timeoutMs);
        var startedAt = _clock.GetUtcNow();
        var hops = new List<TracerouteHop>(clampedHops);
        var reachedTarget = false;
        string? error = null;

        try
        {
            for (var ttl = 1; ttl <= clampedHops; ttl++)
            {
                cancel.ThrowIfCancellationRequested();

                using var ping = new Ping();
                using var registration = cancel.Register(static state =>
                {
                    if (state is Ping p)
                    {
                        try
                        {
                            p.SendAsyncCancel();
                        }
                        catch (InvalidOperationException)
                        {
                        }
                    }
                }, ping);

                var options = new PingOptions(ttl, dontFragment: true);
                var reply = await ping.SendPingAsync(host, clampedTimeout, ProbePayload, options).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();

                var timedOut = reply.Status == IPStatus.TimedOut;
                var address = !timedOut && reply.Address is not null ? reply.Address.ToString() : null;
                long? rtt = !timedOut ? reply.RoundtripTime : null;

                hops.Add(new TracerouteHop(
                    Ttl: ttl,
                    Address: address,
                    RoundTripMs: rtt,
                    Status: reply.Status.ToString(),
                    TimedOut: timedOut));

                if (reply.Status == IPStatus.Success)
                {
                    reachedTarget = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PingException ex)
        {
            error = ex.InnerException?.Message ?? ex.Message;
        }
        catch (NetworkInformationException ex)
        {
            error = ex.Message;
        }

        return new TracerouteResult(
            StartedAtUtc: startedAt,
            CompletedAtUtc: _clock.GetUtcNow(),
            TargetHost: host,
            ReachedTarget: reachedTarget,
            Hops: hops,
            Error: error);
    }

    private static void ReadConnectionDetails(
        IntPtr clientHandle,
        ref Guid guid,
        out string? ssid,
        out string? bssid,
        out int? signalQuality,
        out int? rssiDbm,
        out uint? freqKhz,
        out int? channel,
        out string? band)
    {
        ssid = null;
        bssid = null;
        signalQuality = null;
        rssiDbm = null;
        freqKhz = null;
        channel = null;
        band = null;

        byte[]? bssidBytes = null;
        var connPtr = IntPtr.Zero;
        try
        {
            var result = WlanQueryInterface(
                clientHandle,
                ref guid,
                WlanIntfOpcodeCurrentConnection,
                IntPtr.Zero,
                out var dataSize,
                out connPtr,
                out _);

            if (result == ErrorSuccess && connPtr != IntPtr.Zero && dataSize >= Marshal.SizeOf<WlanConnectionAttributesNative>())
            {
                var attrs = Marshal.PtrToStructure<WlanConnectionAttributesNative>(connPtr);
                var assoc = attrs.AssociationAttributes;
                ssid = DecodeSsid(assoc.Ssid);
                bssidBytes = assoc.Bssid;
                bssid = bssidBytes is not null ? WifiChannelHelper.FormatBssid(bssidBytes) : null;
                signalQuality = assoc.SignalQuality <= 100 ? (int)assoc.SignalQuality : null;
            }
        }
        finally
        {
            if (connPtr != IntPtr.Zero)
            {
                WlanFreeMemory(connPtr);
            }
        }

        rssiDbm = TryQueryInt32(clientHandle, ref guid, WlanIntfOpcodeRssi);

        if (bssidBytes is { Length: 6 })
        {
            freqKhz = TryFindBssFrequencyKhz(clientHandle, ref guid, bssidBytes);
            if (freqKhz is not null)
            {
                (channel, band) = WifiChannelHelper.FromFrequencyKhz(freqKhz);
            }
        }

        if (channel is null)
        {
            var rawChannel = TryQueryInt32(clientHandle, ref guid, WlanIntfOpcodeChannelNumber);
            if (rawChannel is > 0 and <= 255)
            {
                channel = rawChannel;
            }
        }
    }

    private static int? TryQueryInt32(IntPtr clientHandle, ref Guid guid, uint opCode)
    {
        var dataPtr = IntPtr.Zero;
        try
        {
            var result = WlanQueryInterface(
                clientHandle,
                ref guid,
                opCode,
                IntPtr.Zero,
                out var dataSize,
                out dataPtr,
                out _);

            if (result != ErrorSuccess || dataPtr == IntPtr.Zero || dataSize < sizeof(int))
            {
                return null;
            }

            return Marshal.ReadInt32(dataPtr);
        }
        finally
        {
            if (dataPtr != IntPtr.Zero)
            {
                WlanFreeMemory(dataPtr);
            }
        }
    }

    private static uint? TryFindBssFrequencyKhz(IntPtr clientHandle, ref Guid guid, byte[] targetBssid)
    {
        var bssListPtr = IntPtr.Zero;
        try
        {
            var result = WlanGetNetworkBssList(
                clientHandle,
                ref guid,
                IntPtr.Zero,
                Dot11BssTypeInfrastructure,
                bSecurityEnabled: false,
                IntPtr.Zero,
                out bssListPtr);

            if (result != ErrorSuccess || bssListPtr == IntPtr.Zero)
            {
                return null;
            }

            var totalSize = Marshal.ReadInt32(bssListPtr, 0);
            var numItems = Marshal.ReadInt32(bssListPtr, 4);
            var entrySize = Marshal.SizeOf<WlanBssEntryHeaderNative>();
            if (numItems <= 0 || numItems > 1024 || totalSize < 8 + entrySize)
            {
                return null;
            }

            // WLAN_BSS_LIST header is dwTotalSize (4) + dwNumberOfItems (4) = offset 8.
            var cursor = IntPtr.Add(bssListPtr, 8);
            var end = IntPtr.Add(bssListPtr, totalSize);

            for (var i = 0; i < numItems; i++)
            {
                if (IntPtr.Add(cursor, entrySize).ToInt64() > end.ToInt64())
                {
                    break;
                }

                var entry = Marshal.PtrToStructure<WlanBssEntryHeaderNative>(cursor);
                if (entry.Bssid is { Length: 6 } && entry.Bssid.AsSpan().SequenceEqual(targetBssid))
                {
                    return entry.ChCenterFrequencyKhz > 0 ? entry.ChCenterFrequencyKhz : null;
                }

                cursor = IntPtr.Add(cursor, entrySize);
            }

            return null;
        }
        catch (Exception ex) when (ex is ExternalException)
        {
            return null;
        }
        finally
        {
            if (bssListPtr != IntPtr.Zero)
            {
                WlanFreeMemory(bssListPtr);
            }
        }
    }

    private static string? DecodeSsid(Dot11SsidNative ssid)
    {
        if (ssid.SsidLength == 0 || ssid.Ssid is null)
        {
            return null;
        }

        var len = (int)Math.Min(ssid.SsidLength, (uint)ssid.Ssid.Length);
        return Encoding.UTF8.GetString(ssid.Ssid, 0, len);
    }

    private static string FormatInterfaceState(int state) => state switch
    {
        0 => "NotReady",
        1 => "Connected",
        2 => "AdHocNetworkFormed",
        3 => "Disconnecting",
        4 => "Disconnected",
        5 => "Associating",
        6 => "Discovering",
        7 => "Authenticating",
        _ => state == ErrorServiceNotActive ? "ServiceStopped" : $"Unknown ({state})",
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WlanInterfaceInfoNative
    {
        public Guid InterfaceGuid;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string InterfaceDescription;

        public int State;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Dot11SsidNative
    {
        public uint SsidLength;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] Ssid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlanAssociationAttributesNative
    {
        public Dot11SsidNative Ssid;
        public uint BssType;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public byte[] Bssid;

        public uint PhyType;
        public uint PhyIndex;
        public uint SignalQuality;
        public uint RxRate;
        public uint TxRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlanSecurityAttributesNative
    {
        public int SecurityEnabled;
        public int OneXEnabled;
        public uint Dot11AuthAlgorithm;
        public uint Dot11CipherAlgorithm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WlanConnectionAttributesNative
    {
        public int State;
        public int ConnectionMode;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string ProfileName;

        public WlanAssociationAttributesNative AssociationAttributes;
        public WlanSecurityAttributesNative SecurityAttributes;
    }

    // Matches full WLAN_BSS_ENTRY fixed layout (360 bytes on x64/ARM64) so sequential iteration aligns accurately.
    [StructLayout(LayoutKind.Sequential)]
    private struct WlanBssEntryHeaderNative
    {
        public Dot11SsidNative Ssid;
        public uint PhyId;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public byte[] Bssid;

        public uint BssType;
        public uint BssPhyType;
        public int Rssi;
        public uint LinkQuality;
        public byte InRegDomain;
        public ushort BeaconPeriod;
        public ulong Timestamp;
        public ulong HostTimestamp;
        public ushort CapabilityInformation;
        public uint ChCenterFrequencyKhz;

        // Remaining fixed fields: WLAN_RATE_SET = ULONG uRateSetLength (4) + USHORT[126] (252) = 256 bytes,
        // followed by ulIeOffset (4) + ulIeSize (4) = total WLAN_BSS_ENTRY size of 360 bytes.
        public uint RateSetLength;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 126)]
        public ushort[] RateSet;

        public uint IeOffset;
        public uint IeSize;
    }

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(
        uint dwClientVersion,
        IntPtr pReserved,
        out uint pdwNegotiatedVersion,
        out IntPtr phClientHandle);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanEnumInterfaces(
        IntPtr hClientHandle,
        IntPtr pReserved,
        out IntPtr ppInterfaceList);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanQueryInterface(
        IntPtr hClientHandle,
        ref Guid pInterfaceGuid,
        uint opCode,
        IntPtr pReserved,
        out uint pdwDataSize,
        out IntPtr ppData,
        out uint pWlanOpcodeValueType);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanGetNetworkBssList(
        IntPtr hClientHandle,
        ref Guid pInterfaceGuid,
        IntPtr pDot11Ssid,
        uint dot11BssType,
        [MarshalAs(UnmanagedType.Bool)] bool bSecurityEnabled,
        IntPtr pReserved,
        out IntPtr ppWlanBssList);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr pMemory);
}
