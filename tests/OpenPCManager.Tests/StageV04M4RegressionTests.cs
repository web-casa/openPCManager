using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Cli;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Scan;
using Xunit;

namespace OpenPCManager.Tests;

[Collection("RulePackSignScript")]
public sealed class StageV04M4RegressionTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-v04m4-");

    public void Dispose() => _tempDir.Delete(recursive: true);

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenPCManager.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("Repository root not found.");
    }

    [Fact]
    public void HostsSnapshot_CountsSuspiciousEntriesBeyondMaxHostsEntriesCap()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < NetworkPolicy.MaxHostsEntries + 50; i++)
        {
            sb.AppendLine($"127.0.0.1 app-{i}.local");
        }

        sb.AppendLine("0.0.0.0 windowsupdate.com");
        sb.AppendLine("127.0.0.1 api.github.com");

        var snapshot = NetworkPolicy.ParseHostsContent(sb.ToString());
        Assert.True(snapshot.Readable);
        Assert.Equal(NetworkPolicy.MaxHostsEntries + 52, snapshot.TotalActiveEntries);
        Assert.Equal(NetworkPolicy.MaxHostsEntries, snapshot.Entries.Count);
        Assert.Equal(2, snapshot.SuspiciousCount);
    }

    [Fact]
    public void NetworkConnectionRow_IsListening_IncludesUdpV6()
    {
        var udp6 = new NetworkConnectionRow("UDPv6", "::", 5353, "::", 0, "", 1234, "mdns");
        var udp4 = new NetworkConnectionRow("UDP", "0.0.0.0", 5353, "0.0.0.0", 0, "", 1234, "mdns");
        var tcpEst = new NetworkConnectionRow("TCP", "10.0.0.2", 50000, "1.1.1.1", 443, "ESTABLISHED", 4321, "browser");
        var tcpListen = new NetworkConnectionRow("TCP", "0.0.0.0", 443, "0.0.0.0", 0, "LISTEN", 4, "System");

        Assert.True(udp6.IsListening);
        Assert.True(udp4.IsListening);
        Assert.False(tcpEst.IsListening);
        Assert.True(tcpListen.IsListening);
    }

    [Theory]
    [InlineData("2001:db8::1", true)]
    [InlineData("::1", true)]
    [InlineData("::", false)]
    [InlineData("example.com:443", false)]
    public void NetworkPolicy_TryValidateTargetHost_HandlesIpv6Literals(string raw, bool expected)
    {
        Assert.Equal(expected, NetworkPolicy.TryValidateTargetHost(raw, out _));
    }

    [Fact]
    public async Task NetworkViewModel_DisableProxy_PassesEmptyStringsForNullSnapshotFields()
    {
        var reader = new FakeNetworkReader(new ProxyConfigSnapshot(false, null, null, "https://example.com/proxy.pac", false, [], true, "AutoConfigURL (PAC)"));
        var repair = new CapturingNetworkRepair();
        var engine = new NetworkFixEngine(repair, journal: null, TimeProvider.System);
        var overlay = new OverlayViewModel();
        var vm = new NetworkViewModel(overlay, reader, engine.Execute, () => false);

        await vm.EnsureLoadedAsync();
        Assert.True(vm.CanDisableProxy);

        vm.DisableProxyCommand.Execute(null);
        Assert.True(overlay.IsOpen);
        await overlay.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal("", repair.LastExpectedProxyServer);
        Assert.Equal("https://example.com/proxy.pac", repair.LastExpectedAutoConfigUrl);
    }

    [Fact]
    public async Task NetworkViewModel_RunProbe_CatchesUnexpectedExceptionAndSetsProbeError()
    {
        var reader = new ThrowingProbeNetworkReader();
        var vm = new NetworkViewModel(new OverlayViewModel(), reader);

        await vm.EnsureLoadedAsync();
        await vm.RunProbeCommand.ExecuteAsync(null);

        Assert.True(vm.HasProbeError);
        Assert.Contains("boom", vm.ProbeError, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.IsProbing);
    }

    [Fact]
    public void HardwarePolicy_WearPercentAbove100_AcceptedAndClampedToZeroLife()
    {
        Assert.Equal(105, HardwarePolicy.NormalizeWearPercent(105));
        Assert.Equal(255, HardwarePolicy.NormalizeWearPercent(255));
        Assert.Null(HardwarePolicy.NormalizeWearPercent(256));
        Assert.Null(HardwarePolicy.NormalizeWearPercent(-1));

        var rel = new DiskReliabilityInfo("0", 42, 105, 5000, 0, 0, 0, "NVMe");
        var level = HardwarePolicy.ClassifyDiskHealth(0, "OK", rel);
        Assert.Equal(HardwareHealthLevel.Critical, level);

        var baseSnap = SampleHardwareSnapshot(disk0Id: "0", disk1Id: "1");
        var merged = HardwarePolicy.MergeReliability(baseSnap, [rel]);
        Assert.True(merged.HasDeepStorageData);
        Assert.Equal(HardwareHealthLevel.Critical, merged.Disks[0].Health);
    }

    [Fact]
    public void HardwarePolicy_MergeReliability_NoMatchingDisk_KeepsHasDeepStorageDataFalse()
    {
        var baseSnap = SampleHardwareSnapshot(disk0Id: "0", disk1Id: "1");
        var unmatched = new DiskReliabilityInfo("99", 40, 10, 100, 0, 0, 0, "WMI");

        var merged = HardwarePolicy.MergeReliability(baseSnap, [unmatched]);
        Assert.False(merged.HasDeepStorageData);
        Assert.All(merged.Disks, d => Assert.Null(d.Reliability));
    }

    [Fact]
    public async Task HardwareViewModel_ReprobeMergesFromBaseSnapshotAndClearsRecoveredWarnings()
    {
        var overlay = new OverlayViewModel();
        var reader = new FakeHardwareReader(SampleHardwareSnapshot(disk0Id: "0", disk1Id: "1"));
        var responses = new Queue<IReadOnlyList<DiskReliabilityInfo>>(
        [
            [
                new DiskReliabilityInfo("0", 65, 105, 5000, 0, 0, 0, "NVMe"),
                new DiskReliabilityInfo("1", 70, 85, 2000, 0, 0, 0, "NVMe"),
            ],
            [
                new DiskReliabilityInfo("0", 38, 10, 5001, 0, 0, 0, "NVMe"),
            ],
        ]);

        var vm = new HardwareViewModel(
            overlay,
            reader,
            (_, _) => new HelperResponse(HelperStatus.Succeeded, StorageReliability: responses.Dequeue()),
            isInstalledBuild: true);

        await vm.EnsureLoadedAsync();
        Assert.Equal(2, vm.Disks.Count);

        vm.RunDeepDiskProbeCommand.Execute(null);
        await overlay.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("0%", vm.Disks[0].RemainingLifeText);
        Assert.Equal(Loc.Get("HardwareHealth_Critical"), vm.Disks[0].HealthText);
        Assert.Equal("70 °C", vm.Disks[1].TemperatureText);
        Assert.Equal(Loc.Get("HardwareHealth_Warning"), vm.Disks[1].HealthText);

        // Re-probe: disk 0 recovered and disk 1 telemetry disappeared.
        vm.RunDeepDiskProbeCommand.Execute(null);
        await overlay.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("90%", vm.Disks[0].RemainingLifeText);
        Assert.Equal(Loc.Get("HardwareHealth_Healthy"), vm.Disks[0].HealthText);
        Assert.Equal(Loc.Get("Hardware_Unsupported"), vm.Disks[1].TemperatureText);
        Assert.Equal(Loc.Get("HardwareHealth_Healthy"), vm.Disks[1].HealthText);
    }

    [Fact]
    public async Task HardwareViewModel_EmptyDeepProbe_KeepsHasDeepStorageDataFalseAndShowsUnsupported()
    {
        var overlay = new OverlayViewModel();
        var reader = new FakeHardwareReader(SampleHardwareSnapshot(disk0Id: "0", disk1Id: "1"));
        var vm = new HardwareViewModel(
            overlay,
            reader,
            (_, _) => new HelperResponse(HelperStatus.Succeeded, StorageReliability: []),
            isInstalledBuild: true);

        await vm.EnsureLoadedAsync();
        vm.RunDeepDiskProbeCommand.Execute(null);
        await overlay.ConfirmCommand.ExecuteAsync(null);

        Assert.False(vm.HasDeepStorageData);
        Assert.All(vm.Disks, d => Assert.Equal(Loc.Get("Hardware_Unsupported"), d.TemperatureText));
    }

    [Fact]
    public void ReadOnlyPcctlService_Guard_CatchesComAndInvalidOperationExceptions()
    {
        var scanDir = Path.Combine(_tempDir.FullName, "scans");
        var store = new SnapshotStore(scanDir, TimeProvider.System, _ => null);
        var scanner = new Scanner(new ThrowingFileReader(), _ => null, TimeProvider.System);
        var service = new ReadOnlyPcctlService(
            scanner,
            store,
            [],
            "test-user",
            "TestUser",
            networkReader: new ThrowingSnapshotNetworkReader(),
            hardwareReader: new ThrowingHardwareReader());

        var netRes = service.GetNetworkStatus();
        Assert.False(netRes.Ok);
        Assert.Equal(ReadOnlyPcctlService.Failed, netRes.ExitCode);
        Assert.Equal("Failed: InvalidOperationException", netRes.ErrorMessage);

        var hwRes = service.GetHardwareHealth();
        Assert.False(hwRes.Ok);
        Assert.Equal(ReadOnlyPcctlService.Failed, hwRes.ExitCode);
        Assert.Equal("Failed: COMException", hwRes.ErrorMessage);
    }

    [Fact]
    public void RulePackSignScript_KeyGen_RefusesExistingFilesAndIdenticalPaths()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "tools", "rulepack-sign.ps1");
        var outDir = Path.Combine(_tempDir.FullName, "keys");
        Directory.CreateDirectory(outDir);

        var samePath = Path.Combine(outDir, "same.pem");
        var sameRes = RunPowerShell(scriptPath, "KeyGen", "-PrivateKey", samePath, "-PublicKey", samePath);
        Assert.Equal(2, sameRes.ExitCode);

        var privPath = Path.Combine(outDir, "priv.pem");
        var pubPath = Path.Combine(outDir, "pub.pem");
        File.WriteAllText(privPath, "existing");

        var overwriteRes = RunPowerShell(scriptPath, "KeyGen", "-PrivateKey", privPath, "-PublicKey", pubPath);
        Assert.Equal(3, overwriteRes.ExitCode);
        Assert.Equal("existing", File.ReadAllText(privPath));
        Assert.False(File.Exists(pubPath));

        var freshPriv = Path.Combine(outDir, "fresh-priv.pem");
        var freshPub = Path.Combine(outDir, "fresh-pub.pem");
        var freshRes = RunPowerShell(scriptPath, "KeyGen", "-PrivateKey", freshPriv, "-PublicKey", freshPub);
        Assert.Equal(0, freshRes.ExitCode);
        Assert.True(File.Exists(freshPriv));
        Assert.True(File.Exists(freshPub));
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPowerShell(string scriptPath, params string[] args)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return (proc.ExitCode, stdout, stderr);
    }

    private static HardwareSnapshot SampleHardwareSnapshot(string disk0Id, string disk1Id) =>
        new(
            DateTimeOffset.UtcNow,
            new CpuInfo("Test CPU", "TestVendor", 8, 16, 4000, 3200, "X64"),
            new MemorySnapshot(16L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024, []),
            [],
            new MotherboardInfo("TestBoard", "ModelX", "TestBIOS", "1.0", "2026-01-01"),
            [
                new DiskHealthInfo(disk0Id, "NVMe 0", "SSD", "NVMe", 1_000_000_000_000, HardwareHealthLevel.Healthy, "OK"),
                new DiskHealthInfo(disk1Id, "NVMe 1", "SSD", "NVMe", 1_000_000_000_000, HardwareHealthLevel.Healthy, "OK"),
            ],
            new BatteryHealthInfo(false, "", "", null, "AC", null, null, null, null, null),
            HasDeepStorageData: false);

    private sealed class FakeNetworkReader(ProxyConfigSnapshot proxy) : INetworkDiagnosticsReader
    {
        public NetworkLocalSnapshot ReadLocalSnapshot() =>
            new(DateTimeOffset.UtcNow, [], proxy, new HostsSnapshot(true, 0, [], null, 0), [], 0, 0);

        public Task<ConnectivityProbeResult> RunConnectivityProbeAsync(ConnectivityProbeRequest request, CancellationToken cancel = default) =>
            Task.FromResult(new ConnectivityProbeResult(DateTimeOffset.UtcNow, request.TargetHost, request.TargetPort, request.CustomDnsServer, []));
    }

    private sealed class ThrowingProbeNetworkReader : INetworkDiagnosticsReader
    {
        public NetworkLocalSnapshot ReadLocalSnapshot() =>
            new(
                DateTimeOffset.UtcNow,
                [],
                new ProxyConfigSnapshot(false, null, null, null, false, [], false, null),
                new HostsSnapshot(true, 0, [], null, 0),
                [],
                0,
                0);

        public Task<ConnectivityProbeResult> RunConnectivityProbeAsync(ConnectivityProbeRequest request, CancellationToken cancel = default) =>
            Task.FromException<ConnectivityProbeResult>(new InvalidOperationException("Simulated socket boom"));
    }

    private sealed class ThrowingSnapshotNetworkReader : INetworkDiagnosticsReader
    {
        public NetworkLocalSnapshot ReadLocalSnapshot() =>
            throw new InvalidOperationException("sensitive secret path C:\\Users\\Alice");

        public Task<ConnectivityProbeResult> RunConnectivityProbeAsync(ConnectivityProbeRequest request, CancellationToken cancel = default) =>
            throw new NotSupportedException();
    }

    private sealed class ThrowingHardwareReader : IHardwareReader
    {
        public HardwareSnapshot ReadBasicSnapshot() =>
            throw new COMException("sensitive WMI error");
    }

    private sealed class CapturingNetworkRepair : INetworkRepairService
    {
        public string? LastExpectedProxyServer { get; private set; }
        public string? LastExpectedAutoConfigUrl { get; private set; }

        public NetworkFixResult FlushDnsCache() => new(NetworkFixKind.FlushDnsCache, NetworkFixStatus.Succeeded);

        public NetworkFixResult DisableUserProxy(string? expectedProxyServer, string? expectedAutoConfigUrl)
        {
            LastExpectedProxyServer = expectedProxyServer;
            LastExpectedAutoConfigUrl = expectedAutoConfigUrl;
            return new(NetworkFixKind.DisableUserProxy, NetworkFixStatus.Succeeded);
        }

        public NetworkFixResult RestoreUserProxy() => new(NetworkFixKind.RestoreUserProxy, NetworkFixStatus.Succeeded);
        public bool HasUserProxyBackup() => false;
    }

    private sealed class FakeHardwareReader(HardwareSnapshot snapshot) : IHardwareReader
    {
        public HardwareSnapshot ReadBasicSnapshot() => snapshot;
    }

    private sealed class ThrowingFileReader : IFileReader
    {
        public RootState Probe(string directory) => throw new NotSupportedException();
        public IReadOnlyList<DirectoryEntry> List(string directory) => throw new NotSupportedException();
        public FileFacts Identify(string file) => throw new NotSupportedException();
    }
}
