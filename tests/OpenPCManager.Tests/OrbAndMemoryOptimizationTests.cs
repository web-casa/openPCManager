using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class OrbAndMemoryOptimizationTests
{
    [Fact]
    public void DesktopMonitorSettings_ModeDefaultsAndSanitizes()
    {
        var defaults = new DesktopMonitorSettings();
        Assert.Equal(DesktopMonitorMode.Memory, defaults.Mode);

        var bad = new DesktopMonitorSettings { Mode = (DesktopMonitorMode)999 }.Sanitize();
        Assert.Equal(DesktopMonitorMode.Memory, bad.Mode);

        foreach (var mode in Enum.GetValues<DesktopMonitorMode>())
        {
            var valid = new DesktopMonitorSettings { Mode = mode }.Sanitize();
            Assert.Equal(mode, valid.Mode);
        }
    }

    [Fact]
    public void DesktopMonitorFormatter_FormatsAllFourModesCleanly()
    {
        var sample = new ResourceSample(
            CpuPercent: 42.3,
            MemoryUsed: 6L * 1024 * 1024 * 1024,
            MemoryTotal: 10L * 1024 * 1024 * 1024,
            DiskUsed: 50L,
            DiskTotal: 100L,
            DownPerSecond: 2 * 1024 * 1024,
            UpPerSecond: 256 * 1024);

        var mem = DesktopMonitorFormatter.Format(DesktopMonitorMode.Memory, sample, "Memory", "RAM", "CPU", "Net");
        Assert.Equal("60%", mem.PrimaryText);
        Assert.Equal("RAM", mem.SecondaryText);
        Assert.Null(mem.TertiaryText);
        Assert.Equal("Good", mem.ToneKey);
        Assert.InRange(mem.PrimaryRatio, 0.59, 0.61);

        var net = DesktopMonitorFormatter.Format(DesktopMonitorMode.Network, sample, "Network", "RAM", "CPU", "Net");
        Assert.Equal("↓2.0M", net.PrimaryText);
        Assert.Equal("↑256K", net.SecondaryText);
        Assert.Equal("Network", net.TertiaryText);
        Assert.InRange(net.PrimaryRatio, 0.5, 1.0);

        var game = DesktopMonitorFormatter.Format(DesktopMonitorMode.Game, sample, "Game", "RAM", "CPU", "Net");
        Assert.Equal("C 42%", game.PrimaryText);
        Assert.Equal("M 60%", game.SecondaryText);
        Assert.Equal("Game", game.TertiaryText);
        Assert.Equal("Good", game.ToneKey);

        var overview = DesktopMonitorFormatter.Format(DesktopMonitorMode.Overview, sample, "Overview", "RAM", "CPU", "Net");
        Assert.Equal("60%", overview.PrimaryText);
        Assert.Equal("C 42%", overview.SecondaryText);
        Assert.StartsWith("⇅", overview.TertiaryText);
        Assert.InRange(overview.SecondaryRatio, 0.41, 0.43);

        // Mode cycling wraps cleanly forward and backward.
        Assert.Equal(DesktopMonitorMode.Network, DesktopMonitorFormatter.NextMode(DesktopMonitorMode.Memory, 1));
        Assert.Equal(DesktopMonitorMode.Overview, DesktopMonitorFormatter.NextMode(DesktopMonitorMode.Memory, -1));
        Assert.Equal(DesktopMonitorMode.Memory, DesktopMonitorFormatter.NextMode(DesktopMonitorMode.Overview, 1));
    }

    [Fact]
    public void ConfigTransfer_RoundTripsOrbModeAndBootNotification()
    {
        var source = new AppSettings
        {
            BootTimeNotificationEnabled = true,
            LastBootNotifiedKey = "machine-local-key",
            DesktopMonitor = new DesktopMonitorSettings
            {
                Enabled = true,
                Mode = DesktopMonitorMode.Game,
                TopMost = true,
            },
        };

        var exported = ExportedSettings.FromAppSettings(source);
        Assert.Equal(DesktopMonitorMode.Game, exported.DesktopMonitor!.Mode);
        Assert.True(exported.BootTimeNotificationEnabled);

        var target = new AppSettings { LastBootNotifiedKey = "keep-target-key" };
        var count = exported.ApplyTo(target);
        Assert.Equal(ExportedSettings.PortableFieldCount, count);
        Assert.Equal(DesktopMonitorMode.Game, target.DesktopMonitor.Mode);
        Assert.True(target.BootTimeNotificationEnabled);
        Assert.Equal("keep-target-key", target.LastBootNotifiedKey);
    }

    [Fact]
    public void BootNotificationPolicy_RespectsOptInDedupAndAge()
    {
        var now = new DateTimeOffset(2026, 12, 29, 5, 0, 0, TimeSpan.Zero);
        var freshBoot = new BootRecord(
            "boot-123",
            now.AddMinutes(-2),
            20_500,
            10_000,
            10_500,
            BootMetricKind.DiagnosticsBootDuration,
            BootKind.ColdBoot,
            BootTelemetrySource.DiagnosticsPerformance);
        var snap = new BootTimeSnapshot(
            now,
            BootTelemetrySource.DiagnosticsPerformance,
            new BootChannelReport("diag", BootChannelStatus.Available),
            new BootChannelReport("sys", BootChannelStatus.Skipped),
            new BootChannelReport("wl", BootChannelStatus.Skipped),
            FastStartupConfigured: true,
            LastReportedFirmwarePostMs: 3200,
            RecentBoots: [freshBoot],
            SlowApps: [],
            Trend: new BootTrendSummary(BootMetricKind.DiagnosticsBootDuration, BootKind.ColdBoot, 20_500, 24_000, -3_500, 19_000, 28_000, 5));

        // Disabled -> no notify
        Assert.False(BootNotificationPolicy.Evaluate(false, true, snap, null, now).ShouldNotify);
        // No tray -> no notify
        Assert.False(BootNotificationPolicy.Evaluate(true, false, snap, null, now).ShouldNotify);
        // Already notified -> no notify
        Assert.False(BootNotificationPolicy.Evaluate(true, true, snap, "boot-123", now).ShouldNotify);
        // Fresh & enabled -> notify with delta
        var ok = BootNotificationPolicy.Evaluate(true, true, snap, null, now);
        Assert.True(ok.ShouldNotify);
        Assert.Equal("boot-123", ok.BootInstanceKey);
        Assert.Equal(20_500, ok.DurationMs);
        Assert.Equal(-3_500, ok.DeltaVsPriorAvgMs);

        // Stale (> 6h) -> no notify
        var stale = freshBoot with { BootStartUtc = now.AddHours(-7) };
        var staleSnap = snap with { RecentBoots = [stale] };
        Assert.False(BootNotificationPolicy.Evaluate(true, true, staleSnap, null, now).ShouldNotify);
    }

    [Fact]
    public async Task BootTrendViewModel_OmitsUnknownBootKindFromCaption()
    {
        var now = DateTimeOffset.UtcNow;
        var unknownKindBoot = new BootRecord(
            "boot-unk",
            now.AddMinutes(-5),
            24_747,
            10_347,
            14_400,
            BootMetricKind.DiagnosticsBootDuration,
            BootKind.Unknown,
            BootTelemetrySource.DiagnosticsPerformance);
        var snap = new BootTimeSnapshot(
            now,
            BootTelemetrySource.DiagnosticsPerformance,
            new BootChannelReport("diag", BootChannelStatus.Available),
            new BootChannelReport("sys", BootChannelStatus.Skipped),
            new BootChannelReport("wl", BootChannelStatus.Skipped),
            FastStartupConfigured: true,
            LastReportedFirmwarePostMs: null,
            RecentBoots: [unknownKindBoot],
            SlowApps: [],
            Trend: new BootTrendSummary(BootMetricKind.DiagnosticsBootDuration, BootKind.Unknown, 24_747, null, null, 24_747, 24_747, 1));

        var session = new BootHistorySession(new StubBootReader(snap));
        var vm = new BootTrendViewModel(session, () => { });
        await session.RefreshAsync();

        Assert.Equal("24.7 s", vm.LatestCompactText);
        Assert.DoesNotContain("·", vm.MetricCaptionText);
        vm.Detach();
    }

    [Fact]
    public void TrayViewModel_ExposesLastBootShortcut()
    {
        var openedBoot = false;
        var vm = new TrayViewModel(
            new StubMeter(),
            () => HealthSnapshot.Sample,
            () => (true, 2, 1),
            _ => { },
            () => { },
            () => { },
            getLastBootText: () => "Last boot 20.5 s",
            openBootTrend: () => openedBoot = true);

        Assert.True(vm.HasLastBoot);
        Assert.Equal("Last boot 20.5 s", vm.LastBootText);
        vm.OpenBootTrendCommand.Execute(null);
        Assert.True(openedBoot);
    }

    [Fact]
    public void MainViewModel_KeepsSecondaryViewModelsLazyUntilAccessed()
    {
        var session = new ScanSession((_, _) => throw new NotSupportedException());
        var settings = new AppSettings { Shell = ShellMode.Classic, Theme = AppTheme.Light };
        var main = new MainViewModel(
            HealthSnapshot.Sample,
            settings,
            () => { },
            Page.Home,
            new StubSecurityReader(),
            new StubMeter(),
            session);

        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Space)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Network)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Hardware)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Cockpit)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Toolbox)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.History)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.DevEnv)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Diagnostics)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Services)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.ContextMenu)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.SystemClean)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Tidy)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Workbench)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Plans)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Report)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Wizard)));

        // Accessing Space materializes only Space.
        _ = main.Space;
        Assert.True(main.IsViewModelMaterialized(nameof(MainViewModel.Space)));
        Assert.False(main.IsViewModelMaterialized(nameof(MainViewModel.Network)));

        main.Detach();
    }

    private sealed class StubBootReader(BootTimeSnapshot snap) : IBootTimeReader
    {
        public Task<BootTimeSnapshot> ReadAsync(int maxBoots = 30, CancellationToken cancel = default) => Task.FromResult(snap);
    }

    private sealed class StubSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class StubMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(12, 4_000_000_000, 16_000_000_000, 50_000_000_000, 200_000_000_000, 1024, 512);
    }
}
