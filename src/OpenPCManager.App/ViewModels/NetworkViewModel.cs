using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Network;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

public enum NetworkTab
{
    Overview,
    Probe,
    Connections,
    Firewall,
}

public sealed record FirewallProfileChip(string Label, Tone Tone);

public sealed record FirewallRuleRow(
    string Name,
    string DirectionLabel,
    string ActionLabel,
    string ProfileText,
    string PortsText,
    string RiskLabel,
    Tone RiskTone,
    bool IsProtected,
    bool Enabled);

public enum ConnectionFilterMode
{
    All,
    Listening,
    Established,
}

public sealed record NetworkAdapterCard(
    SymbolRegular Icon,
    string Name,
    string Description,
    string StatusText,
    Tone StatusTone,
    string SpeedText,
    string Ipv4Text,
    string GatewayText,
    string DnsText)
{
    public bool HasSpeed => SpeedText.Length > 0;
}

public sealed record HostsEntryRow(
    int LineNumber,
    string Address,
    string HostnamesText,
    bool IsSuspicious,
    string StatusText);

public sealed record PipelineNode(
    string Id,
    string Title,
    string Subtitle,
    SymbolRegular Icon,
    Tone Tone,
    bool ShowConnector);

public sealed record ProbeStepRow(
    string Label,
    string StatusText,
    Tone Tone,
    SymbolRegular Icon,
    string Detail);

public sealed record ConnectionDisplayRow(
    string Protocol,
    Tone ProtocolTone,
    string LocalEndpoint,
    string RemoteEndpoint,
    string State,
    Tone StateTone,
    string ProcessName,
    string ProcessIdText,
    int ProcessId = 0,
    int LocalPort = 0,
    string? ExecutablePath = null,
    bool CanGentleClose = false,
    string CloseToolTip = "",
    bool IsProtectedProcess = false,
    DateTime? ProcessStartTimeUtc = null)
{
    public string CloseAutomationId => $"Network_Close_{ProcessId}_{LocalPort}";

    public override string ToString() => $"{Protocol} {LocalEndpoint} {ProcessName} ({ProcessIdText})";
}

/// <summary>
/// ViewModel for Network Diagnostics &amp; Connections. Strictly offline until the user explicitly
/// triggers <see cref="RunProbeCommand"/>. All repair actions route through <see cref="OverlayViewModel"/>.
/// </summary>
public sealed partial class NetworkViewModel : ObservableObject
{
    public const int MaxDisplayedConnections = 200;

    private readonly INetworkDiagnosticsReader? _reader;
    private readonly OverlayViewModel _overlay;
    private readonly Func<ApprovedNetworkFix, NetworkFixResult>? _executeFix;
    private readonly Func<bool>? _hasProxyBackup;
    private readonly Action? _openHostsFolder;
    private readonly ISystemMeter? _meter;
    private readonly IFirewallReadOnlyReader? _firewallReader;
    private readonly IWifiTracerouteReader? _wifiReader;
    private readonly Func<ApprovedProcessClose, IReadOnlyList<BackgroundAppGroup>, CancellationToken, IProgress<(int, int, string)>, ProcessCloseSummary>? _executeProcessClose;
    private readonly Func<int, bool>? _isCurrentUserProcess;
    private readonly IReadOnlySet<int>? _ancestorPids;
    private readonly int _currentPid;
    private readonly Func<int, DateTime?>? _getProcessStartTimeUtc;
    private readonly List<double> _downHistory = [];
    private readonly List<double> _upHistory = [];
    private NetworkLocalSnapshot? _snapshot;
    private ConnectivityProbeResult? _lastProbe;
    private bool _firewallLoaded;
    private int _firewallSeq;
    private DateTimeOffset _lastLoadedAtUtc;
    private int _loadSeq;

    public NetworkViewModel(
        OverlayViewModel overlay,
        INetworkDiagnosticsReader? reader = null,
        Func<ApprovedNetworkFix, NetworkFixResult>? executeFix = null,
        Func<bool>? hasProxyBackup = null,
        Action? openHostsFolder = null,
        ISystemMeter? meter = null,
        IFirewallReadOnlyReader? firewallReader = null,
        IWifiTracerouteReader? wifiReader = null,
        Func<ApprovedProcessClose, IReadOnlyList<BackgroundAppGroup>, CancellationToken, IProgress<(int, int, string)>, ProcessCloseSummary>? executeProcessClose = null,
        Func<int, bool>? isCurrentUserProcess = null,
        IReadOnlySet<int>? ancestorPids = null,
        int? currentPid = null,
        Func<int, DateTime?>? getProcessStartTimeUtc = null)
    {
        _overlay = overlay;
        _reader = reader;
        _executeFix = executeFix;
        _hasProxyBackup = hasProxyBackup;
        _openHostsFolder = openHostsFolder;
        _meter = meter;
        _firewallReader = firewallReader;
        _wifiReader = wifiReader;
        _executeProcessClose = executeProcessClose;
        _isCurrentUserProcess = isCurrentUserProcess;
        _ancestorPids = ancestorPids;
        _currentPid = currentPid ?? Environment.ProcessId;
        _getProcessStartTimeUtc = getProcessStartTimeUtc;

        ConnectionFilters =
        [
            new(ConnectionFilterMode.All, Loc.Get("Network_FilterAll")),
            new(ConnectionFilterMode.Established, Loc.Get("Network_FilterEstablished")),
            new(ConnectionFilterMode.Listening, Loc.Get("Network_FilterListening")),
        ];
        SelectedConnectionFilter = ConnectionFilters[0];
        BuildPipelineNodes();
    }

    public bool IsSupported => _reader is not null;

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverviewTab))]
    [NotifyPropertyChangedFor(nameof(IsProbeTab))]
    [NotifyPropertyChangedFor(nameof(IsConnectionsTab))]
    [NotifyPropertyChangedFor(nameof(IsFirewallTab))]
    public partial NetworkTab SelectedTab { get; set; } = NetworkTab.Overview;

    public bool IsOverviewTab => SelectedTab == NetworkTab.Overview;
    public bool IsProbeTab => SelectedTab == NetworkTab.Probe;
    public bool IsConnectionsTab => SelectedTab == NetworkTab.Connections;
    public bool IsFirewallTab => SelectedTab == NetworkTab.Firewall;

    [ObservableProperty]
    public partial IReadOnlyList<FirewallProfileChip> FirewallProfiles { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFirewallRules))]
    public partial IReadOnlyList<FirewallRuleRow> FirewallRules { get; private set; } = [];

    public bool HasFirewallRules => FirewallRules.Count > 0;

    [ObservableProperty]
    public partial string FirewallStatusText { get; private set; } = "";

    [ObservableProperty]
    public partial string WifiChipText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasWifiChip { get; private set; }

    [RelayCommand]
    private void SelectTab(NetworkTab tab)
    {
        SelectedTab = tab;
        if (tab == NetworkTab.Firewall && !_firewallLoaded)
        {
            _ = LoadFirewallAsync();
        }
    }

    [RelayCommand]
    public async Task LoadFirewallAsync(CancellationToken cancel = default)
    {
        if (_firewallReader is null)
        {
            return;
        }

        var seq = Interlocked.Increment(ref _firewallSeq);
        try
        {
            var snap = await _firewallReader.AuditAsync(120, cancel);
            if (seq != Volatile.Read(ref _firewallSeq))
            {
                return;
            }

            _firewallLoaded = true;
            FirewallProfiles = snap.Profiles
                .Select(p => new FirewallProfileChip(
                    $"{p.Profile}: {(p.Enabled ? Loc.Get("Network_FwOn") : Loc.Get("Network_FwOff"))}",
                    p.Enabled ? Tone.Good : Tone.Danger))
                .ToList();
            FirewallRules = snap.Rules
                .OrderByDescending(r => r.RiskLevel)
                .ThenByDescending(r => r.Enabled)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .Select(r => new FirewallRuleRow(
                    r.Name,
                    r.Direction == FirewallDirection.Inbound ? Loc.Get("Network_FwInbound") : Loc.Get("Network_FwOutbound"),
                    r.Action == FirewallAction.Allow ? Loc.Get("Network_FwAllow") : Loc.Get("Network_FwBlock"),
                    string.Join(", ", r.Profiles),
                    $"{r.Protocol} {r.LocalPorts}",
                    r.IsProtected ? Loc.Get("Startup_ProtectedBadge") : Loc.Get("FirewallRisk_" + r.RiskLevel),
                    r.RiskLevel == FirewallRiskLevel.High ? Tone.Danger
                        : r.RiskLevel == FirewallRiskLevel.Medium ? Tone.Warn
                        : r.IsProtected ? Tone.Neutral
                        : Tone.Good,
                    r.IsProtected,
                    r.Enabled))
                .ToList();
            FirewallStatusText = snap.Readable
                ? Loc.Format("Network_FwSummary", snap.TotalRuleCount, FirewallRules.Count)
                : (snap.Error ?? Loc.Get("Network_FwUnavailable"));
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Hero summary
    [ObservableProperty]
    public partial string HeroTitle { get; private set; } = "";

    [ObservableProperty]
    public partial string HeroSubtitle { get; private set; } = "";

    [ObservableProperty]
    public partial string HeroStatusText { get; private set; } = "";

    [ObservableProperty]
    public partial Tone HeroTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHeroSpeed))]
    public partial string HeroSpeedText { get; private set; } = "";

    public bool HasHeroSpeed => HeroSpeedText.Length > 0;

    // KPI tiles
    [ObservableProperty]
    public partial string DownloadRateText { get; private set; } = "0 B/s";

    [ObservableProperty]
    public partial string UploadRateText { get; private set; } = "0 B/s";

    [ObservableProperty]
    public partial IReadOnlyList<double> DownloadHistory { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<double> UploadHistory { get; private set; } = [];

    [ObservableProperty]
    public partial int EstablishedCount { get; private set; }

    [ObservableProperty]
    public partial int ListeningCount { get; private set; }

    // Adapters
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAdapters))]
    public partial IReadOnlyList<NetworkAdapterCard> Adapters { get; private set; } = [];

    public bool HasAdapters => Adapters.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleVirtualAdaptersText))]
    public partial bool ShowVirtualAdapters { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHiddenVirtualAdapters))]
    [NotifyPropertyChangedFor(nameof(ToggleVirtualAdaptersText))]
    public partial int HiddenVirtualCount { get; private set; }

    public bool HasHiddenVirtualAdapters => HiddenVirtualCount > 0;

    public string ToggleVirtualAdaptersText => ShowVirtualAdapters
        ? Loc.Get("Network_HideVirtual")
        : Loc.Format("Network_ShowVirtual", HiddenVirtualCount);

    partial void OnShowVirtualAdaptersChanged(bool value)
    {
        if (_snapshot is not null)
        {
            ApplyAdapters(_snapshot);
        }
    }

    [RelayCommand]
    private void ToggleVirtualAdapters() => ShowVirtualAdapters = !ShowVirtualAdapters;

    // Proxy & Hosts
    [ObservableProperty]
    public partial string ProxySummary { get; private set; } = "";

    [ObservableProperty]
    public partial string ProxyDetail { get; private set; } = "";

    [ObservableProperty]
    public partial Tone ProxyTone { get; private set; } = Tone.Good;

    [ObservableProperty]
    public partial bool CanDisableProxy { get; private set; }

    [ObservableProperty]
    public partial bool CanRestoreProxy { get; private set; }

    public bool CanFlushDns => _executeFix is not null;
    public bool CanOpenHostsFolder => _openHostsFolder is not null;

    [ObservableProperty]
    public partial string HostsSummary { get; private set; } = "";

    [ObservableProperty]
    public partial Tone HostsTone { get; private set; } = Tone.Good;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuspiciousHosts))]
    public partial IReadOnlyList<HostsEntryRow> SuspiciousHosts { get; private set; } = [];

    public bool HasSuspiciousHosts => SuspiciousHosts.Count > 0;

    // Probe
    [ObservableProperty]
    public partial string ProbeHost { get; set; } = NetworkPolicy.DefaultProbeHost;

    [ObservableProperty]
    public partial string ProbePortText { get; set; } = NetworkPolicy.DefaultProbePort.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    public partial string CustomDns { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProbeError))]
    public partial string ProbeError { get; private set; } = "";

    public bool HasProbeError => ProbeError.Length > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunProbeCommand))]
    public partial bool IsProbing { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<PipelineNode> PipelineNodes { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProbeSteps))]
    public partial IReadOnlyList<ProbeStepRow> ProbeSteps { get; private set; } = [];

    public bool HasProbeSteps => ProbeSteps.Count > 0;

    // Connections
    [ObservableProperty]
    public partial string ConnectionSearch { get; set; } = "";

    public IReadOnlyList<Choice<ConnectionFilterMode>> ConnectionFilters { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterEstablished))]
    [NotifyPropertyChangedFor(nameof(IsFilterListening))]
    public partial Choice<ConnectionFilterMode> SelectedConnectionFilter { get; set; }

    public bool IsFilterAll => SelectedConnectionFilter?.Value == ConnectionFilterMode.All;
    public bool IsFilterEstablished => SelectedConnectionFilter?.Value == ConnectionFilterMode.Established;
    public bool IsFilterListening => SelectedConnectionFilter?.Value == ConnectionFilterMode.Listening;

    [ObservableProperty]
    public partial string ConnectionsSummary { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnections))]
    public partial IReadOnlyList<ConnectionDisplayRow> Connections { get; private set; } = [];

    public bool HasConnections => Connections.Count > 0;

    partial void OnConnectionSearchChanged(string value) => ApplyConnectionFilter();
    partial void OnSelectedConnectionFilterChanged(Choice<ConnectionFilterMode> value) => ApplyConnectionFilter();

    [RelayCommand]
    private void SelectConnectionFilter(ConnectionFilterMode mode)
    {
        var match = ConnectionFilters.FirstOrDefault(f => f.Value == mode);
        if (match is not null)
        {
            SelectedConnectionFilter = match;
        }
    }

    [RelayCommand]
    private void ApplyPreset(string preset)
    {
        switch (preset)
        {
            case "msft":
                ProbeHost = NetworkPolicy.DefaultProbeHost;
                ProbePortText = "443";
                break;
            case "github":
                ProbeHost = "github.com";
                ProbePortText = "443";
                break;
            case "dns_ali":
                CustomDns = "223.5.5.5";
                break;
            case "dns_cf":
                CustomDns = "1.1.1.1";
                break;
        }
    }

    public void EnsureLoaded()
    {
        if (_snapshot is null)
        {
            Refresh();
        }
    }

    public Task EnsureLoadedAsync(TimeSpan? maxAge = null)
    {
        if (IsLoading)
        {
            return Task.CompletedTask;
        }

        if (_snapshot is null)
        {
            return RefreshAsync();
        }

        if (maxAge is { } age && DateTimeOffset.UtcNow - _lastLoadedAtUtc >= age)
        {
            return RefreshAsync();
        }

        return Task.CompletedTask;
    }

    public void SampleTraffic()
    {
        if (_meter is null)
        {
            return;
        }

        try
        {
            var sample = _meter.Sample();
            var down = Math.Max(0, sample.DownPerSecond);
            var up = Math.Max(0, sample.UpPerSecond);
            DownloadRateText = FormatRate(down);
            UploadRateText = FormatRate(up);

            _downHistory.Add(down);
            _upHistory.Add(up);
            if (_downHistory.Count > Sparkline.Capacity) _downHistory.RemoveAt(0);
            if (_upHistory.Count > Sparkline.Capacity) _upHistory.RemoveAt(0);

            DownloadHistory = [.. _downHistory];
            UploadHistory = [.. _upHistory];
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
        }
    }

    public void Refresh()
    {
        if (_reader is null)
        {
            return;
        }

        _ = Interlocked.Increment(ref _loadSeq);
        var snap = _reader.ReadLocalSnapshot();
        _snapshot = snap;
        _lastLoadedAtUtc = DateTimeOffset.UtcNow;
        ApplySnapshot(snap);
        SampleTraffic();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_reader is null)
        {
            return;
        }

        var seq = Interlocked.Increment(ref _loadSeq);
        IsLoading = true;
        try
        {
            var reader = _reader;
            var snap = await Task.Run(reader.ReadLocalSnapshot);
            if (seq == Volatile.Read(ref _loadSeq))
            {
                _snapshot = snap;
                _lastLoadedAtUtc = DateTimeOffset.UtcNow;
                ApplySnapshot(snap);
                SampleTraffic();
            }

            if (_wifiReader is { } wifiReader)
            {
                var wifi = await Task.Run(wifiReader.ReadWifiInterfaces);
                if (seq == Volatile.Read(ref _loadSeq))
                {
                    var active = wifi.FirstOrDefault(w => w.IsConnected);
                    if (active is not null)
                    {
                        var ch = active.Channel is { } c ? $" · Ch {c}" : "";
                        var sig = active.SignalQualityPercent is { } s ? $" {s}%" : "";
                        WifiChipText = $"Wi-Fi{sig}{ch}";
                        HasWifiChip = true;
                    }
                    else
                    {
                        HasWifiChip = false;
                    }
                }
            }
        }
        catch (Exception e) when (e is System.IO.IOException
            or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception
            or System.Runtime.InteropServices.COMException
            or InvalidOperationException
            or NotSupportedException)
        {
        }
        finally
        {
            if (seq == Volatile.Read(ref _loadSeq))
            {
                IsLoading = false;
            }
        }
    }

    private void ApplySnapshot(NetworkLocalSnapshot snapshot)
    {
        EstablishedCount = snapshot.EstablishedCount;
        ListeningCount = snapshot.ListeningCount;

        var primary = snapshot.Adapters.FirstOrDefault(a => a.IsUp && a.Gateways.Count > 0)
            ?? snapshot.Adapters.FirstOrDefault(a => a.IsUp);

        if (primary is not null)
        {
            HeroTitle = Loc.Format("Network_HeroConnected", primary.Name);
            HeroStatusText = Loc.Get("Network_AdapterUp");
            HeroTone = Tone.Good;
            HeroSpeedText = FormatSpeed(primary.SpeedBitsPerSecond);
            var subParts = new List<string>();
            if (primary.IPv4Addresses.Count > 0) subParts.Add($"IPv4 {primary.IPv4Addresses[0]}");
            if (primary.Gateways.Count > 0) subParts.Add($"{Loc.Get("Network_Gateway")} {primary.Gateways[0]}");
            HeroSubtitle = subParts.Count > 0 ? string.Join("  ·  ", subParts) : primary.Description;
        }
        else
        {
            HeroTitle = Loc.Get("Network_HeroDisconnected");
            HeroSubtitle = Loc.Get("Network_NoAddress");
            HeroStatusText = Loc.Get("Network_AdapterDown");
            HeroTone = Tone.Warn;
            HeroSpeedText = "";
        }

        ApplyAdapters(snapshot);

        var proxy = snapshot.Proxy;
        var hasPac = !string.IsNullOrWhiteSpace(proxy.AutoConfigUrl);
        CanDisableProxy = _executeFix is not null && (proxy.ProxyEnabled || hasPac);
        CanRestoreProxy = _executeFix is not null && (_hasProxyBackup?.Invoke() ?? false);

        if (proxy.HasSuspiciousProxy)
        {
            ProxySummary = Loc.Get("Network_ProxyWarning");
            ProxyTone = Tone.Warn;
        }
        else if (proxy.ProxyEnabled)
        {
            ProxySummary = Loc.Get("Network_ProxyEnabled");
            ProxyTone = Tone.Brand;
        }
        else
        {
            ProxySummary = Loc.Get("Network_ProxyOff");
            ProxyTone = Tone.Good;
        }

        var proxyParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(proxy.ProxyServer)) proxyParts.Add($"{Loc.Get("Network_ProxyServer")}: {proxy.ProxyServer}");
        if (hasPac) proxyParts.Add($"PAC: {proxy.AutoConfigUrl}");
        if (proxy.EnvProxyVariables.Count > 0) proxyParts.Add($"ENV: {string.Join(", ", proxy.EnvProxyVariables)}");
        ProxyDetail = proxyParts.Count > 0 ? string.Join("  ·  ", proxyParts) : Loc.Get("Network_ProxyNone");

        var hosts = snapshot.Hosts;
        if (!hosts.Readable)
        {
            HostsSummary = Loc.Format("Network_HostsUnreadable", hosts.Error ?? "");
            HostsTone = Tone.Warn;
            SuspiciousHosts = [];
        }
        else if (hosts.SuspiciousCount > 0)
        {
            HostsSummary = Loc.Format("Network_HostsSuspicious", hosts.TotalActiveEntries, hosts.SuspiciousCount);
            HostsTone = Tone.Warn;
            SuspiciousHosts = hosts.Entries
                .Where(e => e.IsSuspicious)
                .Take(20)
                .Select(e => new HostsEntryRow(e.LineNumber, e.Address, string.Join(" ", e.Hostnames), true, e.Reason ?? ""))
                .ToList();
        }
        else
        {
            HostsSummary = Loc.Format("Network_HostsClean", hosts.TotalActiveEntries);
            HostsTone = Tone.Good;
            SuspiciousHosts = [];
        }

        BuildPipelineNodes();
        ApplyConnectionFilter();
    }

    private void ApplyAdapters(NetworkLocalSnapshot snapshot)
    {
        var noiseCount = snapshot.Adapters.Count(NetworkPolicy.IsVirtualOrInactiveNoise);
        HiddenVirtualCount = noiseCount;

        var visible = ShowVirtualAdapters
            ? snapshot.Adapters
            : snapshot.Adapters.Where(a => !NetworkPolicy.IsVirtualOrInactiveNoise(a)).ToList();

        Adapters = visible.Select(a =>
        {
            var icon = a.InterfaceType.Contains("Wireless", StringComparison.OrdinalIgnoreCase)
                ? SymbolRegular.Wifi124
                : a.InterfaceType.Contains("Ethernet", StringComparison.OrdinalIgnoreCase)
                    ? SymbolRegular.Desktop24
                    : SymbolRegular.Globe24;
            var status = Loc.Get(a.IsUp ? "Network_AdapterUp" : "Network_AdapterDown");
            var dash = "—";
            return new NetworkAdapterCard(
                icon,
                a.Name,
                a.Description,
                status,
                a.IsUp ? Tone.Good : Tone.Neutral,
                FormatSpeed(a.SpeedBitsPerSecond),
                a.IPv4Addresses.Count > 0 ? string.Join(", ", a.IPv4Addresses) : dash,
                a.Gateways.Count > 0 ? string.Join(", ", a.Gateways) : dash,
                a.DnsServers.Count > 0 ? string.Join(", ", a.DnsServers.Take(2)) : dash);
        }).ToList();
    }

    private void BuildPipelineNodes()
    {
        var primary = _snapshot?.Adapters.FirstOrDefault(a => a.IsUp && a.Gateways.Count > 0)
            ?? _snapshot?.Adapters.FirstOrDefault(a => a.IsUp);

        var localTone = primary is not null ? Tone.Good : (_snapshot is null ? Tone.Neutral : Tone.Warn);
        var localSub = primary is not null
            ? (primary.IPv4Addresses.FirstOrDefault() ?? Loc.Get("Network_AdapterUp"))
            : (_snapshot is null ? Loc.Get("Network_Pending") : Loc.Get("Network_AdapterDown"));

        var gwStep = _lastProbe?.Steps.FirstOrDefault(s => s.Id == "gateway");
        var dnsStep = _lastProbe?.Steps.FirstOrDefault(s => s.Id == "system_dns")
            ?? _lastProbe?.Steps.FirstOrDefault(s => s.Id == "custom_dns");
        var tcpStep = _lastProbe?.Steps.FirstOrDefault(s => s.Id == "tcp_connect");

        static (Tone Tone, string Sub) NodeFrom(ProbeStepResult? step) => step is null
            ? (Tone.Neutral, Loc.Get("Network_Pending"))
            : (ToTone(step.Status), step.LatencyMs is { } ms ? $"{ms} ms" : Loc.Get("NetworkProbeStatus_" + step.Status));

        var (gwTone, gwSub) = NodeFrom(gwStep);
        var (dnsTone, dnsSub) = NodeFrom(dnsStep);
        var (tcpTone, tcpSub) = NodeFrom(tcpStep);

        PipelineNodes =
        [
            new("local", Loc.Get("Network_NodeLocal"), localSub, SymbolRegular.Desktop24, localTone, true),
            new("gateway", Loc.Get("Network_NodeGateway"), gwSub, SymbolRegular.Globe24, gwTone, true),
            new("dns", Loc.Get("Network_NodeDns"), dnsSub, SymbolRegular.Search20, dnsTone, true),
            new("tcp", Loc.Get("Network_NodeTcp"), tcpSub, SymbolRegular.PlugConnected24, tcpTone, false),
        ];
    }

    private void ApplyConnectionFilter()
    {
        if (_snapshot is null)
        {
            Connections = [];
            ConnectionsSummary = "";
            return;
        }

        var mode = SelectedConnectionFilter?.Value ?? ConnectionFilterMode.All;
        var q = ConnectionSearch.Trim();
        IEnumerable<NetworkConnectionRow> filtered = _snapshot.Connections;
        if (mode == ConnectionFilterMode.Listening)
        {
            filtered = filtered.Where(c => c.IsListening);
        }
        else if (mode == ConnectionFilterMode.Established)
        {
            filtered = filtered.Where(c => c.IsEstablished);
        }

        if (q.Length > 0)
        {
            filtered = filtered.Where(c =>
                c.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.LocalPort.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal)
                || c.RemotePort.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal)
                || c.LocalAddress.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.RemoteAddress.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.Protocol.Contains(q, StringComparison.OrdinalIgnoreCase)
                || c.State.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var list = filtered.ToList();
        var ownershipCache = new Dictionary<int, bool>();
        var startTimeCache = new Dictionary<int, DateTime?>();
        Connections = list
            .Take(MaxDisplayedConnections)
            .Select(c =>
            {
                var protoTone = c.Protocol.StartsWith("UDP", StringComparison.OrdinalIgnoreCase) ? Tone.Warn : Tone.Brand;
                var stateTone = c.IsEstablished ? Tone.Good : c.IsListening ? Tone.Brand : Tone.Neutral;
                var policy = PortProcessPolicy.EvaluateClose(c.ProcessId, c.ProcessName, _currentPid, _ancestorPids);
                var canClose = false;
                var closeToolTip = "";
                DateTime? capturedStart = c.ProcessStartTimeUtc;
                if (_executeProcessClose is not null && policy.Allowed)
                {
                    if (!ownershipCache.TryGetValue(c.ProcessId, out var isCurrentUser))
                    {
                        isCurrentUser = _isCurrentUserProcess?.Invoke(c.ProcessId) ?? false;
                        ownershipCache[c.ProcessId] = isCurrentUser;
                    }

                    if (isCurrentUser && capturedStart is null)
                    {
                        if (!startTimeCache.TryGetValue(c.ProcessId, out capturedStart))
                        {
                            capturedStart = _getProcessStartTimeUtc?.Invoke(c.ProcessId);
                            startTimeCache[c.ProcessId] = capturedStart;
                        }
                    }

                    var hasPinnedIdentity = capturedStart is not null && !string.IsNullOrWhiteSpace(c.ExecutablePath);
                    canClose = isCurrentUser && hasPinnedIdentity;
                    closeToolTip = canClose
                        ? Loc.Get("Network_GentleCloseTip")
                        : !isCurrentUser
                            ? Loc.Get("Network_CloseOtherUser")
                            : Loc.Get("Network_CloseProtected");
                }
                else if (!policy.Allowed)
                {
                    closeToolTip = policy.RefusalReason ?? Loc.Get("Network_CloseProtected");
                }

                return new ConnectionDisplayRow(
                    c.Protocol,
                    protoTone,
                    $"{c.LocalAddress}:{c.LocalPort}",
                    c.RemotePort > 0 ? $"{c.RemoteAddress}:{c.RemotePort}" : c.RemoteAddress,
                    c.State,
                    stateTone,
                    c.ProcessName,
                    $"PID {c.ProcessId}",
                    c.ProcessId,
                    c.LocalPort,
                    c.ExecutablePath,
                    canClose,
                    closeToolTip,
                    !policy.Allowed,
                    capturedStart);
            })
            .ToList();

        ConnectionsSummary = list.Count > MaxDisplayedConnections
            ? Loc.Format("Network_ConnectionsCapped", _snapshot.Connections.Count, _snapshot.EstablishedCount, _snapshot.ListeningCount, MaxDisplayedConnections, list.Count)
            : Loc.Format("Network_ConnectionsSummary", list.Count, _snapshot.EstablishedCount, _snapshot.ListeningCount);
    }

    public bool CanCloseConnections => _executeProcessClose is not null;

    [RelayCommand]
    private void CloseConnection(ConnectionDisplayRow? row)
    {
        if (row is null || _executeProcessClose is null || !row.CanGentleClose)
        {
            return;
        }

        // Re-evaluate fail-closed policy at click time rather than trusting cached row state.
        var decision = PortProcessPolicy.EvaluateClose(row.ProcessId, row.ProcessName, _currentPid, _ancestorPids);
        if (!decision.Allowed)
        {
            return;
        }

        if (_isCurrentUserProcess?.Invoke(row.ProcessId) is not true)
        {
            return;
        }

        // Fail closed when the snapshot did not capture a pinned process identity.
        if (row.ProcessStartTimeUtc is not { } capturedStart || string.IsNullOrWhiteSpace(row.ExecutablePath))
        {
            _ = RefreshAsync();
            return;
        }

        // Guard against PID reuse between connection snapshot capture and user click.
        if (_getProcessStartTimeUtc is not null)
        {
            var liveStart = _getProcessStartTimeUtc(row.ProcessId);
            if (liveStart is null || Math.Abs((liveStart.Value - capturedStart).TotalSeconds) > 2.0)
            {
                _ = RefreshAsync();
                return;
            }
        }

        var exePath = row.ExecutablePath;
        var displayName = Path.GetFileNameWithoutExtension(row.ProcessName);
        if (string.IsNullOrWhiteSpace(displayName))
        {
            displayName = row.ProcessName;
        }

        var instance = new ProcessInstance(row.ProcessId, capturedStart, row.ProcessName, exePath, 0, true);
        var group = new BackgroundAppGroup($"port-{row.ProcessId}-{row.LocalPort}", displayName, exePath, 0, 1, true, [instance]);
        _overlay.RequestProcessClose([group], _executeProcessClose, () => { _ = RefreshAsync(); });
    }

    private bool CanRunProbe() => _reader is not null && !IsProbing;

    [RelayCommand(CanExecute = nameof(CanRunProbe))]
    private async Task RunProbeAsync()
    {
        if (_reader is null)
        {
            return;
        }

        if (!NetworkPolicy.TryValidateTargetHost(ProbeHost, out var host))
        {
            ProbeError = Loc.Get("Network_InvalidHost");
            return;
        }

        if (!int.TryParse(ProbePortText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port)
            || !NetworkPolicy.TryValidatePort(port))
        {
            ProbeError = Loc.Get("Network_InvalidPort");
            return;
        }

        if (!NetworkPolicy.TryValidateDnsServer(CustomDns, out var customDnsIp))
        {
            ProbeError = Loc.Get("Network_InvalidDns");
            return;
        }

        ProbeError = "";
        IsProbing = true;
        try
        {
            var result = await _reader.RunConnectivityProbeAsync(
                new ConnectivityProbeRequest(host, port, customDnsIp?.ToString()));
            _lastProbe = result;
            BuildPipelineNodes();
            ProbeSteps = result.Steps.Select(s =>
            {
                var tone = ToTone(s.Status);
                var icon = s.Status switch
                {
                    ProbeStepStatus.Ok => SymbolRegular.CheckmarkCircle24,
                    ProbeStepStatus.Warning => SymbolRegular.Warning24,
                    ProbeStepStatus.Failed => SymbolRegular.ErrorCircle24,
                    _ => SymbolRegular.Circle24,
                };
                return new ProbeStepRow(
                    s.Label,
                    Loc.Get("NetworkProbeStatus_" + s.Status),
                    tone,
                    icon,
                    s.Detail);
            }).ToList();
        }
        catch (OperationCanceledException ex)
        {
            ProbeError = ex.Message;
        }
        catch (Exception ex)
        {
            ProbeError = ex.Message;
        }
        finally
        {
            IsProbing = false;
        }
    }

    [RelayCommand]
    private void FlushDns()
    {
        if (_executeFix is null)
        {
            return;
        }

        var request = new NetworkFixRequest(NetworkFixKind.FlushDnsCache);
        _overlay.RequestNetworkFix(
            request,
            Loc.Get("Network_FlushDns"),
            Loc.Get("Network_FlushDnsSummary"),
            _executeFix,
            result => { _ = RefreshAsync(); });
    }

    [RelayCommand]
    private void DisableProxy()
    {
        if (_executeFix is null || _snapshot is null)
        {
            return;
        }

        var request = new NetworkFixRequest(
            NetworkFixKind.DisableUserProxy,
            _snapshot.Proxy.ProxyServer ?? "",
            _snapshot.Proxy.AutoConfigUrl ?? "");
        _overlay.RequestNetworkFix(
            request,
            Loc.Get("Network_DisableProxy"),
            Loc.Get("Network_DisableProxySummary"),
            _executeFix,
            result => { _ = RefreshAsync(); });
    }

    [RelayCommand]
    private void RestoreProxy()
    {
        if (_executeFix is null)
        {
            return;
        }

        var request = new NetworkFixRequest(NetworkFixKind.RestoreUserProxy);
        _overlay.RequestNetworkFix(
            request,
            Loc.Get("Network_RestoreProxy"),
            Loc.Get("Network_RestoreProxySummary"),
            _executeFix,
            result => { _ = RefreshAsync(); });
    }

    [RelayCommand]
    private void OpenHostsFolder() => _openHostsFolder?.Invoke();

    private static Tone ToTone(ProbeStepStatus status) => status switch
    {
        ProbeStepStatus.Ok => Tone.Good,
        ProbeStepStatus.Warning => Tone.Warn,
        ProbeStepStatus.Failed => Tone.Danger,
        _ => Tone.Neutral,
    };

    private static string FormatSpeed(long bps) =>
        bps >= 1_000_000_000 ? $"{bps / 1_000_000_000.0:0.#} Gbps"
        : bps >= 1_000_000 ? $"{bps / 1_000_000.0:0} Mbps"
        : "";

    private static string FormatRate(long bytesPerSecond) =>
        bytesPerSecond >= 1024 * 1024 ? $"{bytesPerSecond / (1024.0 * 1024.0):0.#} MB/s"
        : bytesPerSecond >= 1024 ? $"{bytesPerSecond / 1024.0:0.#} KB/s"
        : $"{bytesPerSecond} B/s";
}
