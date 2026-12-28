using System.Reflection;
using System.Xml.Linq;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class StageV04M1Tests
{
    [Theory]
    [InlineData("www.msftconnecttest.com", true)]
    [InlineData("github.com", true)]
    [InlineData("1.1.1.1", true)]
    [InlineData("https://example.com", false)]
    [InlineData("example.com/path", false)]
    [InlineData("bad host", false)]
    [InlineData("-bad.com", false)]
    [InlineData("0.0.0.0", false)]
    public void NetworkPolicy_ValidatesTargetHosts(string raw, bool expected)
    {
        Assert.Equal(expected, NetworkPolicy.TryValidateTargetHost(raw, out _));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(443, true)]
    [InlineData(65535, true)]
    [InlineData(0, false)]
    [InlineData(65536, false)]
    public void NetworkPolicy_ValidatesPorts(int port, bool expected)
    {
        Assert.Equal(expected, NetworkPolicy.TryValidatePort(port));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("not-an-ip", false)]
    [InlineData("0.0.0.0", false)]
    public void NetworkPolicy_ValidatesDnsServer(string raw, bool expected)
    {
        Assert.Equal(expected, NetworkPolicy.TryValidateDnsServer(raw, out _));
    }

    [Fact]
    public void NetworkPolicy_ParsesHostsAndFlagsOnlyCriticalRedirects()
    {
        var content = """
            # Comment line
            127.0.0.1 myapp.test dev.local
            0.0.0.0 windowsupdate.com # inline comment
            127.0.0.1 api.github.com
            """;

        var snapshot = NetworkPolicy.ParseHostsContent(content);
        Assert.True(snapshot.Readable);
        Assert.Equal(3, snapshot.TotalActiveEntries);
        Assert.Equal(2, snapshot.SuspiciousCount);
        Assert.False(snapshot.Entries[0].IsSuspicious);
        Assert.True(snapshot.Entries[1].IsSuspicious);
        Assert.True(snapshot.Entries[2].IsSuspicious);
    }

    [Fact]
    public void NetworkPolicy_EvaluatesProxyWarnings()
    {
        Assert.False(NetworkPolicy.EvaluateProxy(false, null, null).HasSuspicious);
        Assert.True(NetworkPolicy.EvaluateProxy(true, "127.0.0.1:7890", null).HasSuspicious);
        Assert.True(NetworkPolicy.EvaluateProxy(false, null, "http://127.0.0.1/proxy.pac").HasSuspicious);
        Assert.True(NetworkPolicy.EvaluateProxy(true, "", null).HasSuspicious);
        Assert.False(NetworkPolicy.EvaluateProxy(true, "proxy.corp.example:8080", null).HasSuspicious);
    }

    [Fact]
    public void ApprovedNetworkFix_HasNoPublicConstructors_AndEnforcesSingleUseAndHash()
    {
        Assert.Empty(typeof(ApprovedNetworkFix).GetConstructors(BindingFlags.Public | BindingFlags.Instance));

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var gate = new ApprovalGate(clock);
        var req = new NetworkFixRequest(NetworkFixKind.DisableUserProxy, "127.0.0.1:7890", null);
        Assert.True(gate.ProposeNetworkFix(req));
        Assert.Null(gate.ApproveNetworkFix(req with { ExpectedProxyServer = "127.0.0.1:8080" }));

        Assert.True(gate.ProposeNetworkFix(req));
        var approved = gate.ApproveNetworkFix(req);
        Assert.NotNull(approved);
        Assert.Null(gate.ApproveNetworkFix(req));

        var fake = new FakeNetworkRepair();
        var engine = new NetworkFixEngine(fake, journal: null, clock);
        var res = engine.Execute(approved);
        Assert.Equal(NetworkFixStatus.Succeeded, res.Status);
        Assert.Equal(1, fake.DisableCalls);
        Assert.Throws<InvalidOperationException>(() => engine.Execute(approved));
    }

    [Fact]
    public async Task NetworkViewModel_IsOfflineByDefault_AndRunsProbeExplicitly()
    {
        var reader = new FakeNetworkReader();
        var repair = new FakeNetworkRepair();
        var clock = TimeProvider.System;
        var engine = new NetworkFixEngine(repair, journal: null, clock);
        var overlay = new OverlayViewModel();
        var vm = new NetworkViewModel(overlay, reader, engine.Execute, () => repair.HasBackup, meter: new FakeMeter());

        vm.EnsureLoaded();
        Assert.Equal(1, reader.LocalReads);
        Assert.Equal(0, reader.ProbeCalls);
        Assert.True(vm.IsOverviewTab);
        Assert.Single(vm.Adapters);
        Assert.Equal(1, vm.HiddenVirtualCount);
        Assert.Equal(2, vm.Connections.Count);
        Assert.Single(vm.DownloadHistory);
        Assert.Single(vm.UploadHistory);
        Assert.Equal(4, vm.PipelineNodes.Count);

        vm.ToggleVirtualAdaptersCommand.Execute(null);
        Assert.Equal(2, vm.Adapters.Count);
        vm.ToggleVirtualAdaptersCommand.Execute(null);
        Assert.Single(vm.Adapters);

        vm.SelectTabCommand.Execute(NetworkTab.Connections);
        Assert.True(vm.IsConnectionsTab);
        vm.SelectConnectionFilterCommand.Execute(ConnectionFilterMode.Listening);
        Assert.True(vm.IsFilterListening);
        Assert.Single(vm.Connections);

        vm.SelectTabCommand.Execute(NetworkTab.Probe);
        Assert.True(vm.IsProbeTab);
        vm.ApplyPresetCommand.Execute("github");
        Assert.Equal("github.com", vm.ProbeHost);
        vm.ApplyPresetCommand.Execute("dns_ali");
        Assert.Equal("223.5.5.5", vm.CustomDns);
        await vm.RunProbeCommand.ExecuteAsync(null);
        Assert.Equal(1, reader.ProbeCalls);
        Assert.NotEmpty(vm.ProbeSteps);
        Assert.Equal(OpenPCManager.App.Controls.Tone.Good, vm.PipelineNodes.Single(n => n.Id == "dns").Tone);

        vm.DisableProxyCommand.Execute(null);
        Assert.True(overlay.IsOpen);
        await overlay.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal(1, repair.DisableCalls);
    }

    [Fact]
    public void NetworkPolicy_IdentifiesVirtualNoiseAdapters()
    {
        var real = new NetworkAdapterInfo("r", "Ethernet", "VirtIO", "Ethernet", true, 1_000_000_000, true, ["10.0.0.2"], [], ["10.0.0.1"], ["10.0.0.1"]);
        var noise6to4 = new NetworkAdapterInfo("n1", "6to4 Adapter", "Microsoft 6to4 Adapter", "Tunnel", false, 0, false, [], [], [], []);
        var noiseKd = new NetworkAdapterInfo("n2", "Ethernet (Kernel Debugger)", "Microsoft Kernel Debug Network Adapter", "Ethernet", false, 0, false, [], [], [], []);

        Assert.False(NetworkPolicy.IsVirtualOrInactiveNoise(real));
        Assert.True(NetworkPolicy.IsVirtualOrInactiveNoise(noise6to4));
        Assert.True(NetworkPolicy.IsVirtualOrInactiveNoise(noiseKd));
    }

    [Fact]
    public void MainViewModel_NavigationRefactor_HighlightsParentHubsAndCapsClassicTabs()
    {
        var session = new ScanSession((_, _) => throw new InvalidOperationException());
        var main = new MainViewModel(
            HealthSnapshot.Sample,
            new AppSettings { Shell = ShellMode.Classic },
            () => { },
            Page.Home,
            new FakeSecurityReader(),
            new FakeMeter(),
            session,
            networkReader: new FakeNetworkReader());

        Assert.Equal(10, main.ClassicTabs.Count);

        main.NavigateCommand.Execute(Page.Cleanup);
        Assert.Contains(main.ClassicTabs, t => t.Page == Page.CleanupHub && t.IsSelected);

        main.NavigateCommand.Execute(Page.Space);
        Assert.Contains(main.ClassicTabs, t => t.Page == Page.CleanupHub && t.IsSelected);

        main.NavigateCommand.Execute(Page.Leftovers);
        Assert.Contains(main.ClassicTabs, t => t.Page == Page.More && t.IsSelected);

        main.NavigateCommand.Execute(Page.History);
        Assert.Contains(main.ClassicTabs, t => t.Page == Page.More && t.IsSelected);

        main.NavigateCommand.Execute(Page.Popups);
        Assert.Contains(main.ClassicTabs, t => t.Page == Page.More && t.IsSelected);

        main.NavigateCommand.Execute(Page.ContextMenu);
        Assert.Contains(main.ClassicTabs, t => t.Page == Page.More && t.IsSelected);

        main.NavigateCommand.Execute(Page.Network);
        Assert.Contains(main.ClassicTabs, t => t.Page == Page.Network && t.IsSelected);
    }

    [Fact]
    public void NetworkDiagnosticsManager_ReadLocalSnapshot_SucceedsOffline()
    {
        var mgr = new NetworkDiagnosticsManager();
        var snap = mgr.ReadLocalSnapshot();
        Assert.NotNull(snap.Adapters);
        Assert.NotNull(snap.Proxy);
        Assert.NotNull(snap.Hosts);
        Assert.NotNull(snap.Connections);
    }

    [Fact]
    public void Resx_AllFourLanguages_ContainEveryM1Key()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var resDir = Path.Combine(root, "src", "OpenPCManager.App", "Resources");
        static HashSet<string> Keys(string file) =>
            XDocument.Load(file).Descendants("data")
                .Select(e => e.Attribute("name")?.Value ?? "")
                .ToHashSet(StringComparer.Ordinal);

        var en = Keys(Path.Combine(resDir, "Strings.resx"));
        foreach (var file in new[] { "Strings.zh-Hans.resx", "Strings.zh-Hant.resx", "Strings.de.resx" })
        {
            var other = Keys(Path.Combine(resDir, file));
            var missing = en.Except(other).ToList();
            Assert.True(missing.Count == 0, $"{file} missing keys: {string.Join(", ", missing)}");
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class FakeMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(10, 1024, 2048, 1024, 4096, 0, 0);
    }

    private sealed class FakeNetworkReader : INetworkDiagnosticsReader
    {
        public int LocalReads { get; private set; }
        public int ProbeCalls { get; private set; }

        public NetworkLocalSnapshot ReadLocalSnapshot()
        {
            LocalReads++;
            return new NetworkLocalSnapshot(
                DateTimeOffset.Now,
                [
                    new("id1", "Ethernet", "Test NIC", "Ethernet", true, 1_000_000_000, true, ["192.168.1.10"], [], ["192.168.1.1"], ["192.168.1.1"]),
                    new("id2", "6to4 Adapter", "Microsoft 6to4 Adapter", "Tunnel", false, 0, false, [], [], [], []),
                ],
                new(true, "127.0.0.1:7890", null, null, false, [], true, "LoopbackProxy"),
                new(true, 1, [new(1, "127.0.0.1", ["myapp.test"], false, null)], null),
                [
                    new("TCP", "0.0.0.0", 8080, "0.0.0.0", 0, "LISTEN", 1234, "node"),
                    new("TCP", "192.168.1.10", 51234, "93.184.216.34", 443, "ESTABLISHED", 4321, "browser"),
                ],
                1,
                1);
        }

        public Task<ConnectivityProbeResult> RunConnectivityProbeAsync(ConnectivityProbeRequest request, CancellationToken cancel = default)
        {
            ProbeCalls++;
            return Task.FromResult(new ConnectivityProbeResult(
                DateTimeOffset.Now, request.TargetHost, request.TargetPort, request.CustomDnsServer,
                [new("system_dns", "System DNS", ProbeStepStatus.Ok, 12, "93.184.216.34")]));
        }
    }

    private sealed class FakeNetworkRepair : INetworkRepairService
    {
        public int DisableCalls { get; private set; }
        public bool HasBackup { get; set; }

        public NetworkFixResult FlushDnsCache() => new(NetworkFixKind.FlushDnsCache, NetworkFixStatus.Succeeded);
        public NetworkFixResult DisableUserProxy(string? expectedProxyServer, string? expectedAutoConfigUrl)
        {
            DisableCalls++;
            HasBackup = true;
            return new(NetworkFixKind.DisableUserProxy, NetworkFixStatus.Succeeded);
        }

        public NetworkFixResult RestoreUserProxy()
        {
            HasBackup = false;
            return new(NetworkFixKind.RestoreUserProxy, NetworkFixStatus.Succeeded);
        }

        public bool HasUserProxyBackup() => HasBackup;
    }
}
