using System.Xml.Linq;
using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class StageV04M2Tests
{
    private sealed class FakeHardwareReader(HardwareSnapshot snapshot) : IHardwareReader
    {
        public HardwareSnapshot ReadBasicSnapshot() => snapshot;
    }

    private sealed class FakeSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class FakeMeter(double? cpu, long usedMem, long totalMem) : ISystemMeter
    {
        public ResourceSample Sample() => new(cpu, usedMem, totalMem, 100, 1000, 0, 0);
    }

    private sealed class FakeHelperTransport(bool isAvailable, HelperResponse response) : IHelperTransport
    {
        public bool IsAvailable => isAvailable;
        public HelperRequest? LastRequest { get; private set; }

        public HelperResponse Send(HelperRequest request, CancellationToken cancel = default)
        {
            LastRequest = request;
            return response;
        }
    }

    private sealed class StubHelperBackend(IReadOnlyList<DiskReliabilityInfo> reliability) : IHelperBackend
    {
        public IReadOnlyList<DiskReliabilityInfo> ReadStorageReliability() => reliability;
        public bool TryFindMachineStartup(StartupSourceKind source, string? valueName, string? taskPath, out StartupEntry? entry) { entry = null; return false; }
        public bool TryReadMachineApprovedBytes(StartupSourceKind source, string valueName, out byte[]? bytes) { bytes = null; return false; }
        public void WriteMachineApprovedBytes(StartupSourceKind source, string valueName, byte[]? bytes) { }
        public bool TryReadMachineTaskEnabled(string taskPath, out bool enabled) { enabled = false; return false; }
        public void WriteMachineTaskEnabled(string taskPath, bool enabled) { }
        public DefenderPuaState ReadDefenderPuaState() => new(false, false, null, null);
        public bool TrySetDefenderPua(ProtectionMode target, out int errorCode) { errorCode = -1; return false; }
        public bool SaveOriginalPuaBackupIfAbsent(ProtectionMode originalMode, DateTimeOffset recordedAt) => false;
        public DefenderPuaBackupRecord? LoadTrustedPuaBackup() => null;
        public void DeleteTrustedPuaBackup() { }
        public bool SaveTrustedStartupBackupIfAbsent(StartupBackupRecord record) => false;
        public StartupBackupRecord? LoadTrustedStartupBackup(string entryId) => null;
        public void DeleteTrustedStartupBackup(string entryId) { }
        public bool TryFindMachineLeftover(OpenPCManager.Core.Leftovers.LeftoverKind kind, string? registrySubKey, string? valueName, string? taskPath, string? serviceName, out OpenPCManager.Core.Leftovers.LeftoverItem? item) { item = null; return false; }
        public OpenPCManager.Core.Leftovers.TargetCheckOutcome VerifyMachineLeftoverTargetMissing(OpenPCManager.Core.Leftovers.LeftoverItem item) => OpenPCManager.Core.Leftovers.TargetCheckOutcome.ConfirmedMissing;
        public bool TrySnapshotMachineKey(string subKey, out OpenPCManager.Core.Leftovers.RegistryKeySnapshot? snapshot) { snapshot = null; return false; }
        public bool TrySnapshotMachineRunValue(string subKey, string valueName, out OpenPCManager.Core.Leftovers.RegistryValueSnapshot? snapshot) { snapshot = null; return false; }
        public bool MachineKeyExists(string subKey) => false;
        public bool MachineRunValueExists(string subKey, string valueName) => false;
        public void DeleteMachineKeyTree(string subKey) { }
        public void DeleteMachineRunValue(string subKey, string valueName) { }
        public void RestoreMachineKey(string subKey, OpenPCManager.Core.Leftovers.RegistryKeySnapshot snapshot) { }
        public void RestoreMachineRunValue(string subKey, OpenPCManager.Core.Leftovers.RegistryValueSnapshot snapshot) { }
        public bool TryReadServiceConfig(string serviceName, out int serviceType, out int startValue, out int? delayedAutoStart) { serviceType = 0; startValue = 0; delayedAutoStart = null; return false; }
        public void WriteServiceStartConfig(string serviceName, int startValue, int? delayedAutoStart, bool updateDelayedAutoStart = false) { }
        public bool SaveTrustedLeftoverBackupIfAbsent(OpenPCManager.Core.Leftovers.LeftoverBackupRecord record) => false;
        public OpenPCManager.Core.Leftovers.LeftoverBackupRecord? LoadTrustedLeftoverBackup(string leftoverId) => null;
        public void DeleteTrustedLeftoverBackup(string leftoverId) { }
    }

    private static HardwareSnapshot SampleSnapshot(bool withBattery = true) => new(
        DateTimeOffset.UtcNow,
        new CpuInfo("Snapdragon X Elite", "Qualcomm", 12, 12, 3400, 3200, "Arm64"),
        new MemorySnapshot(16L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024,
        [
            new MemoryModuleInfo("LPDDR5-0", "Samsung", 16L * 1024 * 1024 * 1024, 8448, "LPDDR5"),
        ]),
        [new GpuInfo("Adreno X1-85", "Qualcomm", 0, "31.0.80.0", "2560x1600")],
        new MotherboardInfo("Contoso", "Book ARM64", "Contoso", "1.2.3", "2026-06-01"),
        [new DiskHealthInfo("0", "KIOXIA NVMe 512GB", "SSD", "NVMe", 512L * 1024 * 1024 * 1024, HardwareHealthLevel.Healthy, "OK")],
        withBattery
            ? new BatteryHealthInfo(true, "BAT0", "LION", 85, "Charging", 50000, 46000, 92.0, 42, 12300)
            : new BatteryHealthInfo(false, "", "", null, "AC", null, null, null, null, null));

    [Fact]
    public void HardwarePolicy_BatteryHealth_CalculatesAndClassifiesHonestly()
    {
        Assert.Null(HardwarePolicy.CalculateBatteryHealthPercent(0, 40000));
        Assert.Null(HardwarePolicy.CalculateBatteryHealthPercent(null, 40000));
        Assert.Null(HardwarePolicy.CalculateBatteryHealthPercent(50000, null));
        Assert.Equal(92.0, HardwarePolicy.CalculateBatteryHealthPercent(50000, 46000));
        Assert.Equal(105.0, HardwarePolicy.CalculateBatteryHealthPercent(50000, 60000));

        Assert.Equal(HardwareHealthLevel.Unknown,
            HardwarePolicy.ClassifyBatteryHealth(new BatteryHealthInfo(false, "", "", null, "AC", null, null, null, null, null)));
        Assert.Equal(HardwareHealthLevel.Unknown,
            HardwarePolicy.ClassifyBatteryHealth(new BatteryHealthInfo(true, "BAT", "LION", 50, "AC", null, null, null, null, null)));
        Assert.Equal(HardwareHealthLevel.Healthy,
            HardwarePolicy.ClassifyBatteryHealth(new BatteryHealthInfo(true, "BAT", "LION", 90, "AC", 50000, 45000, 90, 10, 12000)));
        Assert.Equal(HardwareHealthLevel.Warning,
            HardwarePolicy.ClassifyBatteryHealth(new BatteryHealthInfo(true, "BAT", "LION", 70, "Battery", 50000, 35000, 70, 300, 11500)));
        Assert.Equal(HardwareHealthLevel.Critical,
            HardwarePolicy.ClassifyBatteryHealth(new BatteryHealthInfo(true, "BAT", "LION", 50, "Battery", 50000, 25000, 50, 700, 10900)));
    }

    [Fact]
    public void HardwarePolicy_DiskHealth_NeverFakesHealthyAndUpgradesOnTelemetry()
    {
        Assert.Equal(HardwareHealthLevel.Unknown, HardwarePolicy.ClassifyDiskHealth(null, "Unknown", null));
        Assert.Equal(HardwareHealthLevel.Unknown, HardwarePolicy.ClassifyDiskHealth(5, "Other", null));
        Assert.Equal(HardwareHealthLevel.Healthy, HardwarePolicy.ClassifyDiskHealth(0, "OK", null));
        Assert.Equal(HardwareHealthLevel.Warning, HardwarePolicy.ClassifyDiskHealth(0, "OK",
            new DiskReliabilityInfo("0", 62, 10, 500, 0, 0, 0, "NVMe")));
        Assert.Equal(HardwareHealthLevel.Warning, HardwarePolicy.ClassifyDiskHealth(0, "OK",
            new DiskReliabilityInfo("0", 35, 85, 500, 0, 0, 0, "NVMe")));
        Assert.Equal(HardwareHealthLevel.Critical, HardwarePolicy.ClassifyDiskHealth(0, "OK",
            new DiskReliabilityInfo("0", 78, 10, 500, 0, 0, 0, "NVMe")));
        Assert.Equal(HardwareHealthLevel.Critical, HardwarePolicy.ClassifyDiskHealth(0, "OK",
            new DiskReliabilityInfo("0", 35, 10, 500, 0, 0, 1, "NVMe")));
    }

    [Fact]
    public void HelperReadStorageReliability_ValidatesDispatchesAndRoundTrips()
    {
        var req = HelperRequest.ReadStorageReliability();
        Assert.True(req.Validate(out _));

        // Rejects any unexpected parameter.
        Assert.False((req with { ValueName = "foo" }).Validate(out _));
        Assert.False((req with { HardeningId = "bar" }).Validate(out _));
        Assert.False((req with { HadPriorApprovedValue = true }).Validate(out _));

        var telemetry = new DiskReliabilityInfo("0", 39, 4, 1234, 0, 0, 0, "WMI+NVMe");
        var dispatcher = new HelperDispatcher(new StubHelperBackend([telemetry]), TimeProvider.System);
        var resp = dispatcher.DispatchRawJson(HelperPipeProtocol.SerializeRequest(req));
        Assert.Equal(HelperStatus.Succeeded, resp.Status);
        Assert.NotNull(resp.StorageReliability);
        Assert.Single(resp.StorageReliability);

        var wire = HelperPipeProtocol.SerializeResponse(resp);
        var parsed = HelperPipeProtocol.DeserializeResponse(wire);
        Assert.NotNull(parsed);
        Assert.Equal(39, parsed.StorageReliability![0].TemperatureCelsius);
        Assert.Equal(4, parsed.StorageReliability[0].WearPercent);
        Assert.Equal("WMI+NVMe", parsed.StorageReliability[0].Source);
    }

    [Fact]
    public void HelperEngine_ReadStorageReliability_ReturnsNotInstalledOnPortableAndConsumesToken()
    {
        var req = HelperRequest.ReadStorageReliability();
        var gate = new ApprovalGate();
        Assert.True(gate.ProposeHelperAction(req));
        var approval = gate.ApproveHelperAction(req)!;

        var portable = new HelperEngine(new FakeHelperTransport(false, new(HelperStatus.Succeeded)), null, null, TimeProvider.System);
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(HelperStatus.NotInstalled, portable.ExecuteStorageReliabilityHelper(approval, ct).Status);

        Assert.True(gate.ProposeHelperAction(req));
        var approval2 = gate.ApproveHelperAction(req)!;
        var transport = new FakeHelperTransport(true, new(HelperStatus.Succeeded, StorageReliability: []));
        var installed = new HelperEngine(transport, null, null, TimeProvider.System);
        Assert.Equal(HelperStatus.Succeeded, installed.ExecuteStorageReliabilityHelper(approval2, ct).Status);
        Assert.Throws<InvalidOperationException>(() => installed.ExecuteStorageReliabilityHelper(approval2, ct));
    }

    [Fact]
    public async Task HardwareViewModel_LoadsMergesDeepProbeAndUpdatesSparkline()
    {
        var overlay = new OverlayViewModel();
        var reader = new FakeHardwareReader(SampleSnapshot(withBattery: true));
        var deepItem = new DiskReliabilityInfo("0", 41, 6, 820, 0, 0, 0, "WMI+NVMe");
        var vm = new HardwareViewModel(
            overlay,
            reader,
            (_, _) => new HelperResponse(HelperStatus.Succeeded, StorageReliability: [deepItem]),
            isInstalledBuild: true,
            new FakeMeter(37.4, 9L * 1024 * 1024 * 1024, 16L * 1024 * 1024 * 1024));

        vm.EnsureLoaded();
        Assert.True(vm.HasBattery);
        Assert.Equal("92%", vm.BatteryHealthText);
        Assert.Equal("37%", vm.CpuPercentText);
        Assert.Single(vm.CpuHistory);
        Assert.Single(vm.Disks);
        Assert.False(vm.HasDeepStorageData);

        vm.SelectTabCommand.Execute(HardwareTab.Storage);
        Assert.True(vm.IsStorageTab);
        vm.RunDeepDiskProbeCommand.Execute(null);
        Assert.True(overlay.IsOpen);
        await overlay.ConfirmCommand.ExecuteAsync(null);
        Assert.True(vm.HasDeepStorageData);
        Assert.Equal("41 °C", vm.Disks[0].TemperatureText);
        Assert.Equal("94%", vm.Disks[0].RemainingLifeText);
        Assert.True(vm.Disks[0].HasRemainingLife);

        var noBatteryVm = new HardwareViewModel(overlay, new FakeHardwareReader(SampleSnapshot(withBattery: false)));
        noBatteryVm.EnsureLoaded();
        Assert.False(noBatteryVm.HasBattery);
    }

    [Fact]
    public void MainViewModel_HardwareTab_FitsTenTabBudgetAndHighlights()
    {
        var scan = new ScanSession((_, _) => throw new NotSupportedException());
        var main = new MainViewModel(
            HealthSnapshot.Sample,
            new AppSettings { Shell = ShellMode.Classic },
            () => { },
            Page.Home,
            new FakeSecurityReader(),
            new FakeMeter(20, 4_000, 16_000),
            scan,
            hardwareReader: new FakeHardwareReader(SampleSnapshot()));

        Assert.Equal(10, main.ClassicTabs.Count);
        main.NavigateCommand.Execute(Page.Hardware);
        Assert.True(main.IsHardware);
        Assert.True(main.ShowsThisPc);
        Assert.Contains(main.ClassicTabs, t => t.Page == Page.Hardware && t.IsSelected);

        main.Palette.OpenCommand.Execute(null);
        Assert.Contains(main.Palette.Items, i => i.Title == Loc.Get("Title_Hardware"));
    }

    [Fact]
    public void HardwareReader_LiveNonAdminSmokeTest_DoesNotThrow()
    {
        var snapshot = new HardwareReader().ReadBasicSnapshot();
        Assert.NotNull(snapshot);
        Assert.NotEmpty(snapshot.Cpu.Name);
        Assert.True(snapshot.Memory.TotalBytes > 0);
        Assert.NotEmpty(snapshot.Disks);
    }

    [Fact]
    public void Resx_AllFourLanguages_HaveIdenticalKeys()
    {
        var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "OpenPCManager.App", "Resources"));
        static HashSet<string> ReadKeys(string path) =>
            XDocument.Load(path).Descendants("data")
                .Select(e => e.Attribute("name")?.Value)
                .Where(n => !string.IsNullOrEmpty(n))
                .Cast<string>()
                .ToHashSet(StringComparer.Ordinal);

        var en = ReadKeys(Path.Combine(dir, "Strings.resx"));
        foreach (var file in new[] { "Strings.zh-Hans.resx", "Strings.zh-Hant.resx", "Strings.de.resx" })
        {
            var other = ReadKeys(Path.Combine(dir, file));
            Assert.True(en.SetEquals(other), $"Key mismatch in {file}");
        }
    }
}
