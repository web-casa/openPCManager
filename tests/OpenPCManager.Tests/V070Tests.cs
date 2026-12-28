using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Diagnostics;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class V070Tests
{
    private sealed class StubMeter(double cpu, long memUsed, long memTotal, long diskUsed, long diskTotal) : ISystemMeter
    {
        public ResourceSample Sample() => new(cpu, memUsed, memTotal, diskUsed, diskTotal, 0, 0);
    }

    [Fact]
    public void DiagnosticReportExporter_RedactsUserProfileAcrossHtmlMarkdownAndJson()
    {
        var snap = new RedactedDiagnosticSnapshot(
            GeneratedAtUtc: new DateTimeOffset(2026, 12, 29, 2, 0, 0, TimeSpan.Zero),
            AppVersion: "0.6.0",
            OsDescription: "Windows 11 <Test>",
            Architecture: "Arm64",
            HealthScore: 92,
            SystemDriveFreeBytes: 80L * 1024 * 1024 * 1024,
            SystemDriveTotalBytes: 256L * 1024 * 1024 * 1024,
            CpuPercent: 24.5,
            MemoryUsedBytes: 8L * 1024 * 1024 * 1024,
            MemoryTotalBytes: 16L * 1024 * 1024 * 1024,
            StartupEnabledCount: 5,
            HighImpactStartupCount: 1,
            BackgroundAppCount: 4,
            BackgroundMemoryBytes: 1200L * 1024 * 1024,
            SecuritySummary: @"Defender OK (C:\Users\AliceDemo\AppData)",
            NetworkSummary: "Ethernet connected",
            HardwareSummary: "SSD Healthy",
            DevToolSummaries: [@"dotnet 11.0 at C:\Users\AliceDemo\.dotnet\dotnet.exe"]);

        var md = DiagnosticReportExporter.ToMarkdown(snap, @"C:\Users\AliceDemo", "AliceDemo");
        var json = DiagnosticReportExporter.ToJson(snap, @"C:\Users\AliceDemo", "AliceDemo");
        var html = DiagnosticReportExporter.ToHtml(snap, @"C:\Users\AliceDemo", "AliceDemo");

        Assert.DoesNotContain("AliceDemo", md, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AliceDemo", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AliceDemo", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;Test&gt;", html);
        Assert.Contains("Score 92/100", html);
    }

    [Fact]
    public async Task DiagnosticsViewModel_RunsSymptomsAndNavigatesToTargetPages()
    {
        var navigated = Page.More;
        var vm = new DiagnosticsViewModel(
            new StubMeter(90, 15, 16, 245, 256),
            () => HealthSnapshot.Sample,
            p => navigated = p,
            getStartupStats: () => (9, 4),
            getBoostStats: () => (6, 3L * 1024 * 1024 * 1024));

        await vm.RunSymptomAsync(DiagnosticSymptom.SlowBoot);
        Assert.True(vm.HasResult);
        Assert.NotEmpty(vm.Findings);

        var firstAction = vm.Findings.First(f => f.HasAction);
        vm.NavigateFindingCommand.Execute(firstAction);
        Assert.Equal(Page.Startup, navigated);

        await vm.RunSymptomAsync(DiagnosticSymptom.DiskFull);
        Assert.Contains(vm.Findings, f => f.ActionPage == Page.Cleanup);

        await vm.RunSymptomAsync(DiagnosticSymptom.SystemLag);
        Assert.Contains(vm.Findings, f => f.ActionPage == Page.Boost);
    }

    private sealed class StubDevEnvInspector(DevEnvSnapshot snap) : IDevEnvInspector
    {
        public Task<DevEnvSnapshot> InspectAsync(CancellationToken cancellationToken = default) => Task.FromResult(snap);
    }

    [Fact]
    public async Task DevEnvViewModel_LoadsSnapshotSwitchesTabsAndCopiesSummary()
    {
        var snap = new DevEnvSnapshot(
            DateTimeOffset.UtcNow,
            [
                new(".NET SDK", "dotnet.exe", true, "11.0.101", @"C:\dotnet\dotnet.exe"),
                new("Go", "go.exe", false, null, null),
            ],
            [
                new("WSL", "Ubuntu", @"C:\Users\demo\ext4.vhdx", 4L * 1024 * 1024 * 1024, "wsl --shutdown"),
            ],
            [
                new("nuget", "NuGet Packages", @"C:\Users\demo\.nuget\packages", 1024L * 1024 * 512, 1200, true, true),
            ],
            4L * 1024 * 1024 * 1024,
            1024L * 1024 * 512);

        string? copied = null;
        var vm = new DevEnvViewModel(new StubDevEnvInspector(snap), null, s => copied = s, () => { });
        await vm.RefreshAsync();

        Assert.True(vm.HasScanned);
        Assert.Equal("1 / 2", vm.InstalledCountText);
        Assert.True(vm.HasVirtualDisks);
        Assert.True(vm.HasCaches);

        vm.SelectTabCommand.Execute(DevEnvTab.VirtualDisks);
        Assert.True(vm.IsVirtualDisksTab);

        vm.SelectTabCommand.Execute(DevEnvTab.Caches);
        Assert.True(vm.IsCachesTab);

        vm.CopySummaryCommand.Execute(null);
        Assert.NotNull(copied);
        Assert.Contains(".NET SDK", copied!);
        Assert.Contains("Ubuntu", copied);
    }
}
