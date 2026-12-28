using System.Text.Json;
using OpenPCManager.Core;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Network;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave1CockpitMcpTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-wave1-w4-");

    public void Dispose() => _tempDir.Delete(recursive: true);

    [Fact]
    public void HardwareHistoryStore_CapsAt90NewestAndSortsChronologically()
    {
        var path = Path.Combine(_tempDir.FullName, "history.json");
        var store = new HardwareHistoryStore(path);
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        var samples = Enumerable.Range(0, 120)
            .Select(i => new HardwareHistorySample(
                TimestampUtc: start.AddHours(i),
                CpuPercent: i % 100,
                RamUsedBytes: (i + 1) * 1024L * 1024L * 100L,
                RamTotalBytes: 16L * 1024 * 1024 * 1024,
                GpuPercent: i % 50,
                DiskFreeBytes: 500_000_000_000L - i * 1_000_000_000L,
                DiskTempCelsius: 35 + (i % 20),
                DiskWearPercent: 5,
                BatteryHealthPercent: 92.5,
                BatteryCycleCount: 140,
                BatteryChargePercent: 80,
                NetUpBytesPerSec: 1000 + i,
                NetDownBytesPerSec: 2000 + i))
            .Reverse()
            .ToList();

        Assert.True(store.Save(samples));

        var reloaded = store.Load();
        Assert.Equal(HardwareHistoryStore.DefaultMaxSamples, reloaded.Count);
        Assert.Equal(90, reloaded.Count);
        Assert.Equal(start.AddHours(30), reloaded[0].TimestampUtc);
        Assert.Equal(start.AddHours(119), reloaded[^1].TimestampUtc);
        for (var i = 1; i < reloaded.Count; i++)
        {
            Assert.True(reloaded[i].TimestampUtc >= reloaded[i - 1].TimestampUtc);
        }

        // Appending one newer sample evicts the oldest (hour 30 -> hour 31).
        var afterAppend = store.Record(new HardwareHistorySample(
            TimestampUtc: start.AddHours(120),
            CpuPercent: 55.5,
            RamUsedBytes: 8L * 1024 * 1024 * 1024,
            RamTotalBytes: 16L * 1024 * 1024 * 1024));
        Assert.Equal(90, afterAppend.Count);
        Assert.Equal(start.AddHours(31), afterAppend[0].TimestampUtc);
        Assert.Equal(start.AddHours(120), afterAppend[^1].TimestampUtc);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void HardwareHistoryStore_ComputesTrendsAccurately()
    {
        var t0 = new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);
        var samples = new[]
        {
            new HardwareHistorySample(t0.AddMinutes(20), 60, 1200, 2000, GpuPercent: 40, DiskTempCelsius: 50, BatteryChargePercent: 70),
            new HardwareHistorySample(t0, 20, 800, 2000, GpuPercent: 10, DiskTempCelsius: 40, BatteryChargePercent: 90),
            new HardwareHistorySample(t0.AddMinutes(10), 40, 1000, 2000, GpuPercent: null, DiskTempCelsius: 45, BatteryChargePercent: 80),
        };

        var trends = HardwareHistoryStore.ComputeTrends(samples);

        Assert.True(trends.TryGetValue("cpuPercent", out var cpu));
        Assert.Equal(20, cpu.Min);
        Assert.Equal(60, cpu.Max);
        Assert.Equal(40, cpu.Average);
        Assert.Equal(40, cpu.Delta);
        Assert.Equal(3, cpu.SampleCount);
        Assert.Equal(TimeSpan.FromMinutes(20), cpu.Span);

        Assert.True(trends.TryGetValue("gpuPercent", out var gpu));
        Assert.Equal(2, gpu.SampleCount);
        Assert.Equal(10, gpu.Min);
        Assert.Equal(40, gpu.Max);
        Assert.Equal(25, gpu.Average);
        Assert.Equal(30, gpu.Delta);

        Assert.True(trends.TryGetValue("batteryChargePercent", out var battery));
        Assert.Equal(-20, battery.Delta);
        Assert.Equal(90, battery.Earliest);
        Assert.Equal(70, battery.Latest);

        var single = HardwareHistoryStore.ComputeTrends([samples[1]]);
        Assert.Equal(0, single["cpuPercent"].Delta);
        Assert.Equal(TimeSpan.Zero, single["cpuPercent"].Span);
    }

    [Fact]
    public void HardwareHistoryStore_RecoversGracefullyFromCorruptAndMissingFiles()
    {
        var path = Path.Combine(_tempDir.FullName, "corrupt-history.json");
        var store = new HardwareHistoryStore(path);

        Assert.Empty(store.Load());

        File.WriteAllText(path, "{not valid json!!!");
        Assert.Empty(store.Load());

        File.WriteAllText(path, "null");
        Assert.Empty(store.Load());

        var sample = new HardwareHistorySample(
            TimestampUtc: DateTimeOffset.UtcNow,
            CpuPercent: double.NaN,
            RamUsedBytes: 4096,
            RamTotalBytes: 8192,
            GpuPercent: double.PositiveInfinity,
            BatteryHealthPercent: double.NegativeInfinity);
        var updated = store.Record(sample);
        Assert.Single(updated);
        Assert.Equal(0, updated[0].CpuPercent);
        Assert.Null(updated[0].GpuPercent);
        Assert.Null(updated[0].BatteryHealthPercent);
    }

    [Fact]
    public void HardwareHistoryStore_IsThreadSafeUnderConcurrentRecords()
    {
        var path = Path.Combine(_tempDir.FullName, "concurrent-history.json");
        var store = new HardwareHistoryStore(path);
        var baseTime = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);

        Parallel.For(0, 100, i =>
        {
            store.Record(new HardwareHistorySample(
                TimestampUtc: baseTime.AddSeconds(i),
                CpuPercent: i % 100,
                RamUsedBytes: 1024 + i,
                RamTotalBytes: 8192));
        });

        var loaded = store.Load();
        Assert.Equal(90, loaded.Count);
        Assert.Equal(baseTime.AddSeconds(99), loaded[^1].TimestampUtc);
    }

    [Fact]
    public void HardwareReportExporter_RedactsSensitiveValuesByDefault()
    {
        const string host = "SECRET-HOST-99";
        const string user = "alice_private";
        const string serial = "SN-ABC-987654";
        const string userPathBackslash = @"C:\Users\alice_private\AppData\Local\temp";
        const string userPathSlash = "C:/Users/alice_private/Documents/hw.log";

        var snapshot = CreateSampleSnapshot(
            note: $"Host={host}, User={user}, Serial Number: {serial}, Path={userPathBackslash}, Alt={userPathSlash}");
        var history = new[]
        {
            HardwareHistorySample.FromSnapshot(snapshot, cpuPercent: 32.5, gpuPercent: 18.0, diskFreeBytes: 100_000_000_000),
            HardwareHistorySample.FromSnapshot(snapshot with { CapturedAt = snapshot.CapturedAt.AddMinutes(5) }, cpuPercent: 48.0, gpuPercent: 26.0, diskFreeBytes: 99_500_000_000),
        };
        var options = new HardwareReportOptions(
            RedactSensitiveData: true,
            HostName: host,
            UserName: user,
            SerialNumbers: [serial],
            UserProfilePaths: [@"C:\Users\alice_private"]);

        var md = HardwareReportExporter.ExportMarkdown(snapshot, history, options);
        var json = HardwareReportExporter.ExportJson(snapshot, history, options);

        Assert.Contains(HardwareReportExporter.RedactedPlaceholder, md);
        Assert.DoesNotContain(host, md, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(user, md, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(serial, md, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alice_private", md, StringComparison.OrdinalIgnoreCase);

        Assert.Contains(HardwareReportExporter.RedactedPlaceholder, json);
        Assert.DoesNotContain(host, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(user, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(serial, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alice_private", json, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("Redacted").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("Trends").TryGetProperty("cpuPercent", out _));

        // Explicit raw opt-out keeps values intact.
        var rawOptions = options with { RedactSensitiveData = false };
        var rawMd = HardwareReportExporter.ExportMarkdown(snapshot, history, rawOptions);
        var rawJson = HardwareReportExporter.ExportJson(snapshot, history, rawOptions);
        Assert.Contains(host, rawMd);
        Assert.Contains(user, rawMd);
        Assert.Contains(serial, rawMd);
        Assert.Contains(serial, rawJson);
    }

    [Fact]
    public void FirewallPolicy_ProtectsCoreRulesAndAllowsCustomRules()
    {
        Assert.True(FirewallPolicy.IsProtectedRule("CoreNet-IPv6-In", "Core Networking"));
        Assert.True(FirewallPolicy.IsProtectedRule("Windows Update Delivery", "Windows Update"));
        Assert.True(FirewallPolicy.IsProtectedRule("Defender Inbound", "Microsoft Defender"));
        Assert.True(FirewallPolicy.IsProtectedRule("DNS Query", "", serviceName: "Dnscache"));
        Assert.True(FirewallPolicy.IsProtectedRule("DHCP Lease", "", serviceName: "Dhcp"));
        Assert.True(FirewallPolicy.IsProtectedRule("AppContainer Loopback Exemption", "Loopback"));
        Assert.True(FirewallPolicy.IsProtectedRule("mDNS (UDP-In)", "mDNS"));
        Assert.True(FirewallPolicy.IsProtectedRule("System Rule", "@FirewallAPI.dll,-25000"));
        Assert.True(FirewallPolicy.IsProtectedRule("Custom", "", serviceName: "wuauserv"));
        Assert.True(FirewallPolicy.IsProtectedRule("AV", "", applicationName: @"C:\ProgramData\Microsoft\Windows Defender\MsMpEng.exe"));

        // svchost.exe alone without protected name/group/service must NOT be protected.
        Assert.False(FirewallPolicy.IsProtectedRule(
            "ThirdPartySvc",
            "ThirdParty",
            serviceName: "ThirdPartySvc",
            applicationName: @"C:\Windows\System32\svchost.exe"));

        Assert.False(FirewallPolicy.IsProtectedRule(
            "MyCustomGameServer",
            "Games",
            serviceName: null,
            applicationName: @"C:\Games\server.exe"));
    }

    [Fact]
    public void FirewallPolicy_ClassifiesPublicAnyInboundRisk()
    {
        var publicAnyHigh = new FirewallRuleEntry(
            Name: "WideOpenPublic",
            Description: "Risky",
            Group: "Custom",
            ApplicationName: @"C:\Tools\app.exe",
            ServiceName: null,
            Protocol: "TCP",
            LocalPorts: "*",
            RemotePorts: "*",
            LocalAddresses: "*",
            RemoteAddresses: "*",
            Direction: FirewallDirection.Inbound,
            Action: FirewallAction.Allow,
            Enabled: true,
            Profiles: [FirewallProfileKind.Public]);

        var annotatedHigh = FirewallPolicy.Annotate(publicAnyHigh);
        Assert.False(annotatedHigh.IsProtected);
        Assert.Equal(FirewallRiskLevel.High, annotatedHigh.RiskLevel);
        Assert.NotNull(annotatedHigh.RiskReason);

        var publicWideRangeHigh = publicAnyHigh with { LocalPorts = "1000-5000" };
        Assert.Equal(FirewallRiskLevel.High, FirewallPolicy.EvaluateRisk(publicWideRangeHigh).Level);

        var publicSinglePort = publicAnyHigh with { LocalPorts = "8080" };
        Assert.Equal(FirewallRiskLevel.Medium, FirewallPolicy.EvaluateRisk(publicSinglePort).Level);

        var privateWideAny = publicAnyHigh with { Profiles = [FirewallProfileKind.Private] };
        Assert.Equal(FirewallRiskLevel.Medium, FirewallPolicy.EvaluateRisk(privateWideAny).Level);

        var privateScoped = publicAnyHigh with
        {
            Profiles = [FirewallProfileKind.Private],
            LocalPorts = "8080",
            RemoteAddresses = "192.168.1.0/24",
        };
        Assert.Equal(FirewallRiskLevel.None, FirewallPolicy.EvaluateRisk(privateScoped).Level);

        var disabled = publicAnyHigh with { Enabled = false };
        Assert.Equal(FirewallRiskLevel.None, FirewallPolicy.EvaluateRisk(disabled).Level);

        var blockRule = publicAnyHigh with { Action = FirewallAction.Block };
        Assert.Equal(FirewallRiskLevel.None, FirewallPolicy.EvaluateRisk(blockRule).Level);

        var outbound = publicAnyHigh with { Direction = FirewallDirection.Outbound };
        Assert.Equal(FirewallRiskLevel.None, FirewallPolicy.EvaluateRisk(outbound).Level);

        Assert.Equal(
            [FirewallProfileKind.Domain, FirewallProfileKind.Private, FirewallProfileKind.Public],
            FirewallPolicy.ParseProfileBitmask(0x7FFFFFFF));
        Assert.Equal([FirewallProfileKind.Public], FirewallPolicy.ParseProfileBitmask(FirewallPolicy.ProfileBitPublic));
        Assert.Empty(FirewallPolicy.ParseProfileBitmask(0));
    }

    [Fact]
    public void FirewallBackupStore_PersistsFirstOriginalAndRecoversFromCorruptJson()
    {
        var path = Path.Combine(_tempDir.FullName, "fw-backups.json");
        var store = new FirewallBackupStore(path);
        var now = new DateTimeOffset(2026, 12, 28, 6, 0, 0, TimeSpan.Zero);

        var first = new FirewallRuleBackupEntry("MyRule", @"C:\App\app.exe", "Custom", FirewallDirection.Inbound, true, now);
        var secondAttempt = first with { OriginalEnabled = false, BackedUpAtUtc = now.AddMinutes(5) };

        Assert.True(store.SaveOriginalIfAbsent(first));
        Assert.False(store.SaveOriginalIfAbsent(secondAttempt));

        var reloaded = new FirewallBackupStore(path).Get("myrule");
        Assert.NotNull(reloaded);
        Assert.True(reloaded.OriginalEnabled);
        Assert.Equal(@"C:\App\app.exe", reloaded.ApplicationName);

        Assert.True(store.Save(secondAttempt));
        Assert.False(store.Get("MyRule")!.OriginalEnabled);

        Assert.True(store.Remove("MyRule"));
        Assert.Null(store.Get("MyRule"));

        File.WriteAllText(path, "corrupt{{{");
        Assert.Empty(store.LoadAll());
    }

    [Fact]
    public async Task FirewallAuditor_RejectsEmptyRuleNameWithoutTouchingSystem()
    {
        var ct = TestContext.Current.CancellationToken;
        var auditor = new FirewallAuditor(new FirewallBackupStore(Path.Combine(_tempDir.FullName, "auditor-fw.json")));

        var setRes = await auditor.SetRuleEnabledAsync("   ", false, ct);
        Assert.False(setRes.Succeeded);
        Assert.False(setRes.Verified);

        var restoreRes = await auditor.RestoreRuleAsync("NonExistentRuleForUnitTest", ct);
        Assert.False(restoreRes.Succeeded);
        Assert.Contains("No backup", restoreRes.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopMonitorSettings_HasSafeDefaultsAndSanitizes()
    {
        var defaults = new DesktopMonitorSettings();
        Assert.False(defaults.Enabled);
        Assert.False(defaults.TopMost);
        Assert.Equal(0.90, defaults.Opacity);
        Assert.Equal(DesktopMonitorEdge.None, defaults.AutoHideEdge);
        Assert.True(defaults.ShowCpu);
        Assert.True(defaults.ShowRam);
        Assert.True(defaults.ShowNet);
        Assert.True(defaults.ShowTemp);
        Assert.Null(defaults.Left);
        Assert.Null(defaults.Top);

        var dirty = new DesktopMonitorSettings
        {
            Opacity = 5.0,
            AutoHideEdge = (DesktopMonitorEdge)99,
            Left = double.NaN,
            Top = double.PositiveInfinity,
        }.Sanitize();

        Assert.Equal(DesktopMonitorSettings.MaxOpacity, dirty.Opacity);
        Assert.Equal(DesktopMonitorEdge.None, dirty.AutoHideEdge);
        Assert.Null(dirty.Left);
        Assert.Null(dirty.Top);

        var low = new DesktopMonitorSettings { Opacity = 0.01 }.Sanitize();
        Assert.Equal(DesktopMonitorSettings.MinOpacity, low.Opacity);

        var nanOpacity = new DesktopMonitorSettings { Opacity = double.NaN }.Sanitize();
        Assert.Equal(DesktopMonitorSettings.DefaultOpacity, nanOpacity.Opacity);
    }

    [Fact]
    public void DesktopMonitorLayout_ClampsAndSnapsEdges()
    {
        var area = new MonitorRect(0, 0, 1920, 1040);

        Assert.Equal(new MonitorPoint(0, 0), DesktopMonitorLayout.ClampToWorkArea(-50, -30, 220, 64, area));
        Assert.Equal(new MonitorPoint(1700, 976), DesktopMonitorLayout.ClampToWorkArea(2500, 1500, 220, 64, area));
        Assert.Equal(new MonitorPoint(400, 300), DesktopMonitorLayout.ClampToWorkArea(400, 300, 220, 64, area));

        // Oversized widget pins to work-area origin.
        Assert.Equal(new MonitorPoint(0, 0), DesktopMonitorLayout.ClampToWorkArea(100, 100, 2400, 1200, area));

        // Non-finite inputs fall back to origin.
        Assert.Equal(new MonitorPoint(0, 0), DesktopMonitorLayout.ClampToWorkArea(double.NaN, double.NegativeInfinity, 220, 64, area));

        // Negative origin multi-monitor support.
        var secondary = new MonitorRect(-1920, 0, 1920, 1080);
        Assert.Equal(new MonitorPoint(-1920, 0), DesktopMonitorLayout.ClampToWorkArea(-2100, -50, 220, 64, secondary));

        // Edge snapping.
        Assert.Equal(DesktopMonitorEdge.Left, DesktopMonitorLayout.SnapEdge(8, 300, 220, 64, area));
        Assert.Equal(DesktopMonitorEdge.Right, DesktopMonitorLayout.SnapEdge(1692, 300, 220, 64, area));
        Assert.Equal(DesktopMonitorEdge.Top, DesktopMonitorLayout.SnapEdge(600, 10, 220, 64, area));
        Assert.Equal(DesktopMonitorEdge.Bottom, DesktopMonitorLayout.SnapEdge(600, 970, 220, 64, area));
        Assert.Equal(DesktopMonitorEdge.None, DesktopMonitorLayout.SnapEdge(600, 400, 220, 64, area));

        // Corner picks closest edge.
        Assert.Equal(DesktopMonitorEdge.Left, DesktopMonitorLayout.SnapEdge(2, 12, 220, 64, area));
        Assert.Equal(DesktopMonitorEdge.Top, DesktopMonitorLayout.SnapEdge(12, 2, 220, 64, area));

        // ApplyEdgeSnap aligns flush and clamps orthogonal coordinate.
        Assert.Equal(new MonitorPoint(1700, 976), DesktopMonitorLayout.ApplyEdgeSnap(1500, 1200, 220, 64, area, DesktopMonitorEdge.Right));
        Assert.Equal(new MonitorPoint(0, 300), DesktopMonitorLayout.ApplyEdgeSnap(50, 300, 220, 64, area, DesktopMonitorEdge.Left));
        Assert.Equal(new MonitorPoint(500, 0), DesktopMonitorLayout.ApplyEdgeSnap(500, 50, 220, 64, area, DesktopMonitorEdge.Top));
        Assert.Equal(new MonitorPoint(500, 976), DesktopMonitorLayout.ApplyEdgeSnap(500, 900, 220, 64, area, DesktopMonitorEdge.Bottom));
    }

    private static HardwareSnapshot CreateSampleSnapshot(string note) => new(
        CapturedAt: new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero),
        Cpu: new CpuInfo("Example CPU", "ExampleVendor", 8, 16, 4800, 3600, "x64"),
        Memory: new MemorySnapshot(
            TotalBytes: 32L * 1024 * 1024 * 1024,
            UsedBytes: 12L * 1024 * 1024 * 1024,
            AvailableBytes: 20L * 1024 * 1024 * 1024,
            Modules: [new MemoryModuleInfo("DIMM_A1", "Corsair", 16L * 1024 * 1024 * 1024, 5600, "DIMM")]),
        Gpus: [new GpuInfo("Example GPU", "ExampleGpuVendor", 8L * 1024 * 1024 * 1024, "32.0.1", "OK")],
        Motherboard: new MotherboardInfo("ExampleBoard", "B850-Pro", "AMI", "1.0", "2026-01-01"),
        Disks:
        [
            new DiskHealthInfo(
                DeviceId: @"\\.\PHYSICALDRIVE0",
                FriendlyName: "NVMe SSD 1TB",
                MediaType: "SSD",
                BusType: "NVMe",
                SizeBytes: 1_000_000_000_000,
                Health: HardwareHealthLevel.Healthy,
                OperationalStatus: "OK",
                Reliability: new DiskReliabilityInfo(@"\\.\PHYSICALDRIVE0", 39, 4, 1200, 0, 0, 0, "StorageWmi")),
        ],
        Battery: new BatteryHealthInfo(
            Present: true,
            Name: "BAT0",
            Chemistry: "Li-Ion",
            ChargePercent: 85,
            PowerStatus: "Discharging",
            DesignedCapacityMWh: 60000,
            FullChargedCapacityMWh: 55000,
            HealthPercent: 91.7,
            CycleCount: 112,
            VoltageMv: 11400,
            IsRelativeCapacity: false,
            Note: note),
        HasDeepStorageData: true);
}
