using System.Text.Json;
using OpenPCManager.Core;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Popups;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Security;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave2AutomationTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-wave2-wd-");

    public void Dispose() => _tempDir.Delete(recursive: true);

    [Fact]
    public void ConfigTransfer_RoundTrip_PreservesPortableSettingsAndMachineLocalState()
    {
        var sourceSettings = new AppSettings
        {
            Shell = ShellMode.Classic,
            Theme = AppTheme.Dark,
            LargeText = true,
            Effects = false,
            Language = "de",
            ShowTrayIcon = false,
            MinimizeToTray = true,
            PopupMonitorEnabled = true,
            PopupBlockingEnabled = false,
            AllowOnlineRuleCheck = true,
            CleanupReminderEnabled = true,
            LowDiskReminderThresholdGb = 35,
            PeriodicReminderDays = 7,
            LastReminderShownUtc = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero),
            DesktopMonitor = new DesktopMonitorSettings
            {
                Enabled = true,
                TopMost = true,
                Opacity = 0.72,
                AutoHideEdge = DesktopMonitorEdge.Right,
                ShowCpu = true,
                ShowRam = false,
                ShowNet = true,
                ShowTemp = false,
                Left = 1420,
                Top = 64,
            },
        };

        var rulePath = @"C:\Program Files\AdVendor\notifier.exe";
        var ruleId = PopupPolicy.MakeRuleId(rulePath, "PromoWnd");
        var rules = new List<PopupBlockRule>
        {
            new(
                Id: ruleId,
                ImageName: "notifier.exe",
                ExecutablePath: rulePath,
                WindowClass: "PromoWnd",
                Enabled: true,
                CreatedAt: new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero),
                BlockedCount: 42,
                LastBlockedAt: new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero)),
        };

        var exclusions = new List<CleanupExclusionEntry>
        {
            new("ex-ext", CleanupExclusionKind.Extension, ".bak", Enabled: true, Note: "Keep backups"),
            new("ex-rule", CleanupExclusionKind.RuleId, "browser.chrome.cache", Enabled: false),
            new("ex-prefix", CleanupExclusionKind.PrefixPath, @"D:\Projects\Keep", Enabled: true),
        };

        var t0 = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        var history = new List<HardwareHistorySample>
        {
            new(t0, 22.5, 6_000_000_000, 16_000_000_000, GpuPercent: 12.0, DiskTempCelsius: 38),
            new(t0.AddHours(1), 41.0, 7_500_000_000, 16_000_000_000, GpuPercent: 30.0, DiskTempCelsius: 44),
        };

        var bundle = ConfigTransferService.BuildBundle(
            sourceSettings,
            rules,
            exclusions,
            history,
            new ConfigExportOptions(IncludeHistory: true, RedactPaths: true),
            appVersion: "0.6.0",
            exportedAtUtc: t0.AddHours(2));

        var json = ConfigTransferService.ExportToJson(bundle);
        Assert.DoesNotContain("lastReminderShownUtc", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("1420", json, StringComparison.Ordinal);
        Assert.DoesNotContain("blockedCount", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lastBlockedAt", json, StringComparison.OrdinalIgnoreCase);

        var parsed = ConfigTransferService.ParseAndValidate(json);
        Assert.True(parsed.Succeeded, parsed.Error);
        Assert.NotNull(parsed.Bundle);
        Assert.Empty(parsed.Warnings);

        var existingReminder = new DateTimeOffset(2026, 11, 10, 5, 0, 0, TimeSpan.Zero);
        var targetSettings = new AppSettings
        {
            LastReminderShownUtc = existingReminder,
            DesktopMonitor = new DesktopMonitorSettings { Left = 100, Top = 200 },
        };
        var targetRules = new List<PopupBlockRule>();
        var targetExclusions = new List<CleanupExclusionEntry>();
        var targetHistory = new List<HardwareHistorySample>();

        var importResult = ConfigTransferService.ApplyImport(
            parsed.Bundle,
            targetSettings,
            targetRules,
            targetExclusions,
            targetHistory,
            nowUtc: t0.AddHours(3));

        Assert.True(importResult.Succeeded, importResult.Error);
        Assert.Equal(ExportedSettings.PortableFieldCount, importResult.AppliedSettingsCount);
        Assert.Equal(1, importResult.ImportedRulesCount);
        Assert.Equal(3, importResult.ImportedExclusionsCount);
        Assert.Equal(2, importResult.ImportedHistoryCount);
        Assert.Empty(importResult.Warnings);

        // Portable settings applied
        Assert.Equal(ShellMode.Classic, targetSettings.Shell);
        Assert.Equal(AppTheme.Dark, targetSettings.Theme);
        Assert.True(targetSettings.LargeText);
        Assert.False(targetSettings.Effects);
        Assert.Equal("de", targetSettings.Language);
        Assert.False(targetSettings.ShowTrayIcon);
        Assert.True(targetSettings.MinimizeToTray);
        Assert.False(targetSettings.PopupBlockingEnabled);
        Assert.True(targetSettings.AllowOnlineRuleCheck);
        Assert.True(targetSettings.CleanupReminderEnabled);
        Assert.Equal(35, targetSettings.LowDiskReminderThresholdGb);
        Assert.Equal(7, targetSettings.PeriodicReminderDays);
        Assert.True(targetSettings.DesktopMonitor.Enabled);
        Assert.True(targetSettings.DesktopMonitor.TopMost);
        Assert.Equal(0.72, targetSettings.DesktopMonitor.Opacity);
        Assert.Equal(DesktopMonitorEdge.Right, targetSettings.DesktopMonitor.AutoHideEdge);
        Assert.False(targetSettings.DesktopMonitor.ShowRam);
        Assert.False(targetSettings.DesktopMonitor.ShowTemp);

        // Machine-local fields preserved
        Assert.Equal(existingReminder, targetSettings.LastReminderShownUtc);
        Assert.Equal(100, targetSettings.DesktopMonitor.Left);
        Assert.Equal(200, targetSettings.DesktopMonitor.Top);

        // Imported popup rule resets runtime counters
        Assert.Single(targetRules);
        Assert.Equal(ruleId, targetRules[0].Id);
        Assert.Equal(0, targetRules[0].BlockedCount);
        Assert.Null(targetRules[0].LastBlockedAt);
        Assert.Equal(3, targetExclusions.Count);
        Assert.Equal(2, targetHistory.Count);
    }

    [Fact]
    public void ConfigTransfer_RedactsCrossUserPathsAndExpandsOnlyWithTargetProfile()
    {
        var bobExe = @"C:\Users\Bob\AppData\Local\PopAd\pop.exe";
        var bobRuleId = PopupPolicy.MakeRuleId(bobExe, "AdTipWnd");
        var alicePath = @"D:\Users\Alice.Smith\Documents\keep.db";
        var carolPath = "C:/Users/Carol/Downloads/**";

        var rules = new List<PopupBlockRule>
        {
            new(bobRuleId, "pop.exe", bobExe, "AdTipWnd", Enabled: true, DateTimeOffset.UtcNow),
        };
        var exclusions = new List<CleanupExclusionEntry>
        {
            new("ex-1", CleanupExclusionKind.ExactPath, alicePath, Note: @"Owned by C:\Users\Bob and Bob"),
            new("ex-2", CleanupExclusionKind.GlobPattern, carolPath, Note: "Downloads cache"),
            new("ex-ext", CleanupExclusionKind.Extension, ".sqlite"),
        };

        var bundle = ConfigTransferService.BuildBundle(
            new AppSettings(),
            rules,
            exclusions,
            hardwareHistory: null,
            new ConfigExportOptions(IncludeHistory: false, RedactPaths: true),
            userName: "Bob",
            userProfilePath: @"C:\Users\Bob");

        var json = ConfigTransferService.ExportToJson(bundle);
        Assert.DoesNotContain("Bob", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Alice.Smith", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Carol", json, StringComparison.OrdinalIgnoreCase);

        var parsed = ConfigTransferService.ParseAndValidate(json);
        Assert.True(parsed.Succeeded, parsed.Error);
        Assert.NotNull(parsed.Bundle);
        Assert.Null(parsed.Bundle.HardwareHistory);
        Assert.Equal(@"C:\Users\<user>\AppData\Local\PopAd\pop.exe", parsed.Bundle.PopupRules[0].ExecutablePath);
        Assert.Equal(@"C:\Users\<user>\Documents\keep.db", parsed.Bundle.CleanupExclusions[0].Pattern);
        Assert.Equal(@"Owned by C:\Users\<user> and <user>", parsed.Bundle.CleanupExclusions[0].Note);
        Assert.Equal("C:/Users/<user>/Downloads/**", parsed.Bundle.CleanupExclusions[1].Pattern);

        // Without targetUserProfilePath, tokenized entries are skipped with explicit warnings.
        var noProfileRules = new List<PopupBlockRule>();
        var noProfileExclusions = new List<CleanupExclusionEntry>();
        var skippedResult = ConfigTransferService.ApplyImport(
            parsed.Bundle, new AppSettings(), noProfileRules, noProfileExclusions);
        Assert.True(skippedResult.Succeeded);
        Assert.Equal(0, skippedResult.ImportedRulesCount);
        Assert.Equal(1, skippedResult.ImportedExclusionsCount); // Only .sqlite extension imports
        Assert.Empty(noProfileRules);
        Assert.Equal(3, skippedResult.Warnings.Count);

        // With valid targetUserProfilePath, tokenized entries expand cleanly.
        var expandedRules = new List<PopupBlockRule>();
        var expandedExclusions = new List<CleanupExclusionEntry>();
        var expandedResult = ConfigTransferService.ApplyImport(
            parsed.Bundle,
            new AppSettings(),
            expandedRules,
            expandedExclusions,
            targetUserProfilePath: @"C:\Users\TargetUser");
        Assert.True(expandedResult.Succeeded);
        Assert.Equal(1, expandedResult.ImportedRulesCount);
        Assert.Equal(3, expandedResult.ImportedExclusionsCount);
        Assert.Equal(@"C:\Users\TargetUser\AppData\Local\PopAd\pop.exe", expandedRules[0].ExecutablePath);
        Assert.Equal(@"C:\Users\TargetUser\Documents\keep.db", expandedExclusions[0].Pattern);
        Assert.Equal(@"C:\Users\TargetUser/Downloads/**", expandedExclusions[1].Pattern);
    }

    [Fact]
    public void ConfigTransfer_ParseAndValidate_RejectsInvalidCorruptOversizedAndWrongSchema()
    {
        Assert.False(ConfigTransferService.ParseAndValidate("").Succeeded);
        Assert.False(ConfigTransferService.ParseAndValidate("{not-json").Succeeded);
        Assert.False(ConfigTransferService.ParseAndValidate("[]").Succeeded);

        var validBundle = ConfigTransferService.BuildBundle(
            new AppSettings { Theme = AppTheme.Light },
            exportedAtUtc: new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.Zero));
        var validJson = ConfigTransferService.ExportToJson(validBundle);

        // Oversized check
        var oversized = ConfigTransferService.ParseAndValidate(validJson, maxBytes: 16);
        Assert.False(oversized.Succeeded);
        Assert.Contains("maximum allowed size", oversized.Error, StringComparison.OrdinalIgnoreCase);

        // Wrong schema version
        var wrongSchema = validJson.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 99", StringComparison.Ordinal);
        var wrongSchemaRes = ConfigTransferService.ParseAndValidate(wrongSchema);
        Assert.False(wrongSchemaRes.Succeeded);
        Assert.Contains("schemaVersion", wrongSchemaRes.Error, StringComparison.OrdinalIgnoreCase);

        // Missing schema version
        var missingSchema = validJson.Replace("\"schemaVersion\": 1,", "", StringComparison.Ordinal);
        Assert.False(ConfigTransferService.ParseAndValidate(missingSchema).Succeeded);

        // Unknown field rejected by UnmappedMemberHandling.Disallow
        var withExtraProp = validJson.TrimEnd()[..^1] + ", \"unexpectedField\": true }";
        Assert.False(ConfigTransferService.ParseAndValidate(withExtraProp).Succeeded);

        // Integer enum spoofing rejected
        var spoofedEnum = validJson.Replace("\"theme\": \"light\"", "\"theme\": 999", StringComparison.Ordinal);
        Assert.False(ConfigTransferService.ParseAndValidate(spoofedEnum).Succeeded);

        // Unsupported schema version passed directly to ApplyImport never mutates target
        var target = new AppSettings { Theme = AppTheme.Dark };
        var badBundle = validBundle with { SchemaVersion = 2 };
        var failedApply = ConfigTransferService.ApplyImport(badBundle, target);
        Assert.False(failedApply.Succeeded);
        Assert.Equal(AppTheme.Dark, target.Theme);
    }

    [Fact]
    public void ConfigTransfer_ParseAndValidate_SkipsUnsafeAndDuplicateEntriesWithWarnings()
    {
        var goodExe = @"C:\Apps\Helper\promo.exe";
        var goodId = PopupPolicy.MakeRuleId(goodExe, "TipWnd");
        var protectedId = PopupPolicy.MakeRuleId(@"C:\Windows\explorer.exe", "AdWnd");

        var json = $$"""
        {
          "schemaVersion": 1,
          "exportedAtUtc": "2026-12-26T00:00:00Z",
          "appVersion": "0.6.0",
          "settings": {
            "theme": "dark",
            "language": "xx-INVALID",
            "lowDiskReminderThresholdGb": 999,
            "periodicReminderDays": -5,
            "desktopMonitor": {
              "opacity": 0.05
            }
          },
          "popupRules": [
            { "id": "{{goodId}}", "imageName": "promo.exe", "executablePath": "{{goodExe.Replace("\\", "\\\\")}}", "windowClass": "TipWnd", "enabled": true },
            { "id": "{{goodId}}", "imageName": "promo.exe", "executablePath": "{{goodExe.Replace("\\", "\\\\")}}", "windowClass": "TipWnd", "enabled": true },
            { "id": "{{protectedId}}", "imageName": "explorer.exe", "executablePath": "C:\\Windows\\explorer.exe", "windowClass": "AdWnd", "enabled": true },
            { "id": "bad-id", "imageName": "bad.exe", "executablePath": "C:\\Apps\\bad.exe", "windowClass": null, "enabled": true },
            { "id": "{{PopupPolicy.MakeRuleId(@"\\server\share\ad.exe", null)}}", "imageName": "ad.exe", "executablePath": "\\\\server\\share\\ad.exe", "windowClass": null, "enabled": true }
          ],
          "cleanupExclusions": [
            { "id": "ok-1", "kind": "extension", "pattern": ".tmpkeep", "enabled": true },
            { "id": "ok-1", "kind": "extension", "pattern": ".dup", "enabled": true },
            { "id": "unc-1", "kind": "exactPath", "pattern": "\\\\server\\share\\file.txt", "enabled": true },
            { "id": "bad-ext", "kind": "extension", "pattern": "*.bad*", "enabled": true }
          ]
        }
        """;

        var result = ConfigTransferService.ParseAndValidate(json);
        Assert.True(result.Succeeded, result.Error);
        Assert.NotNull(result.Bundle);
        Assert.Null(result.Bundle.Settings.Language);
        Assert.Equal(200, result.Bundle.Settings.LowDiskReminderThresholdGb);
        Assert.Equal(0, result.Bundle.Settings.PeriodicReminderDays);
        Assert.Equal(DesktopMonitorSettings.MinOpacity, result.Bundle.Settings.DesktopMonitor!.Opacity);
        Assert.Single(result.Bundle.PopupRules);
        Assert.Equal(goodId, result.Bundle.PopupRules[0].Id);
        Assert.Single(result.Bundle.CleanupExclusions);
        Assert.Equal("ok-1", result.Bundle.CleanupExclusions[0].Id);
        Assert.True(result.Warnings.Count >= 10);
    }

    [Fact]
    public void SaveToFileAtomic_WritesValidJsonAndRefusesUncAndDevicePaths()
    {
        var bundle = ConfigTransferService.BuildBundle(
            new AppSettings { Theme = AppTheme.Light },
            exportedAtUtc: new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));

        var targetPath = Path.Combine(_tempDir.FullName, "export", "config-bundle.json");
        Assert.True(ConfigTransferService.SaveToFileAtomic(targetPath, bundle, out var okError));
        Assert.Null(okError);
        Assert.True(File.Exists(targetPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(targetPath)!, "*.tmp"));

        var parsed = ConfigTransferService.ParseAndValidate(File.ReadAllText(targetPath));
        Assert.True(parsed.Succeeded, parsed.Error);

        // Overwrite works cleanly.
        var updated = bundle with { AppVersion = "0.6.1" };
        Assert.True(ConfigTransferService.SaveToFileAtomic(targetPath, updated));
        Assert.Equal("0.6.1", ConfigTransferService.ParseAndValidate(File.ReadAllText(targetPath)).Bundle!.AppVersion);

        string[] rejectedPaths =
        [
            "",
            "   ",
            @"\\server\share\config.json",
            "//server/share/config.json",
            @"\\.\pipe\openpcmanager",
            @"\\?\C:\temp\config.json",
            @"\??\C:\temp\config.json",
            @"relative\config.json",
            Path.Combine(_tempDir.FullName, "NUL.json"),
            Path.Combine(_tempDir.FullName, "CON"),
            Path.Combine(_tempDir.FullName, "COM1.json"),
        ];

        foreach (var badPath in rejectedPaths)
        {
            Assert.False(ConfigTransferService.SaveToFileAtomic(badPath, bundle, out var err), $"Should refuse: {badPath}");
            Assert.False(string.IsNullOrWhiteSpace(err));
        }
    }

    [Fact]
    public void SystemAuditSummaryBuilder_HandlesUnknownGoodAttentionAndRisk()
    {
        var now = new DateTimeOffset(2026, 12, 26, 14, 0, 0, TimeSpan.Zero);

        // All null -> Unknown
        var empty = SystemAuditSummaryBuilder.Build(generatedAtUtc: now);
        Assert.Equal(AuditStatusTone.Unknown, empty.OverallTone);
        Assert.Equal(SystemAuditSummaryBuilder.SchemaVersion, empty.SchemaVersion);
        Assert.Equal(now, empty.GeneratedAtUtc);

        // Healthy baseline -> Good
        var goodSummary = SystemAuditSummaryBuilder.Build(
            securityChecks: [new("antivirus", CheckState.Good, "antivirus_on"), new("uac", CheckState.Good, "uac_on")],
            defenderExclusions: new DefenderExclusionAudit(true, false, [], now),
            firewall: CreateFirewallSnapshot(readable: true, truncated: false, highRisk: 0, mediumRisk: 0, enabledAll: true),
            network: CreateNetworkSnapshot(suspiciousProxy: false, autoConfigUrl: null, suspiciousHosts: 0),
            hardware: CreateHardwareSnapshot(HardwareHealthLevel.Healthy, batteryHealth: 92.0, diskTemp: 39, diskWear: 5),
            generatedAtUtc: now);

        Assert.Equal(AuditStatusTone.Good, goodSummary.OverallTone);
        Assert.Empty(goodSummary.ReasonKeys);
        Assert.True(goodSummary.Firewall!.CountsComplete);
        Assert.Equal(2, goodSummary.Security!.Good);
        Assert.Equal(0, goodSummary.DefenderExclusions!.Total);
        Assert.Equal(39, goodSummary.Hardware!.MaxDiskTempCelsius);

        // Truncated firewall with missing totals -> Attention + CountsComplete = false
        var incompleteFw = new FirewallAuditSnapshot(
            CapturedAtUtc: now,
            Readable: true,
            HasElevatedAccess: false,
            Profiles: [new FirewallProfileStatus(FirewallProfileKind.Public, true, FirewallAction.Block, FirewallAction.Allow, false, false)],
            Rules: [],
            TotalRuleCount: 1500,
            Truncated: true,
            TotalHighRiskCount: -1,
            TotalMediumRiskCount: -1);
        var incompleteSummary = SystemAuditSummaryBuilder.Build(firewall: incompleteFw, generatedAtUtc: now);
        Assert.Equal(AuditStatusTone.Attention, incompleteSummary.OverallTone);
        Assert.False(incompleteSummary.Firewall!.CountsComplete);
        Assert.Contains("firewall.counts_incomplete", incompleteSummary.ReasonKeys);

        // Truncated firewall WITH explicit totals -> CountsComplete = true + Risk when high risk > 0
        var completeTruncatedFw = incompleteFw with { TotalHighRiskCount = 2, TotalMediumRiskCount = 4 };
        var riskSummary = SystemAuditSummaryBuilder.Build(
            securityChecks: [new("firewall", CheckState.Risk, "firewall_off")],
            defenderExclusions: DefenderExclusionPolicy.Audit([@"C:\"], [], [], readAtUtc: now),
            firewall: completeTruncatedFw,
            network: CreateNetworkSnapshot(suspiciousProxy: true, autoConfigUrl: "http://evil.local/proxy.pac", suspiciousHosts: 1),
            hardware: CreateHardwareSnapshot(HardwareHealthLevel.Critical, batteryHealth: 50.0, diskTemp: 78, diskWear: 96),
            generatedAtUtc: now);

        Assert.Equal(AuditStatusTone.Risk, riskSummary.OverallTone);
        Assert.True(riskSummary.Firewall!.CountsComplete);
        Assert.Equal(2, riskSummary.Firewall.HighRiskCount);
        Assert.Equal(4, riskSummary.Firewall.MediumRiskCount);
        Assert.Contains("security.checks_at_risk", riskSummary.ReasonKeys);
        Assert.Contains("defender.critical_exclusions", riskSummary.ReasonKeys);
        Assert.Contains("firewall.high_risk_rules", riskSummary.ReasonKeys);
        Assert.Contains("network.suspicious_proxy", riskSummary.ReasonKeys);
        Assert.Contains("network.suspicious_hosts", riskSummary.ReasonKeys);
        Assert.Contains("hardware.critical", riskSummary.ReasonKeys);
    }

    [Fact]
    public void SystemAuditSummaryBuilder_ToSanitizedJson_NeverLeaksSensitiveIdentifiers()
    {
        const string secretUser = "secret_alice";
        const string secretHost = "WORKSTATION-TOPSECRET";
        const string secretSerial = "SERIAL-XYZ-998877";
        const string secretPath = @"C:\Users\secret_alice\Downloads\private.exe";
        const string secretIp = "203.0.113.42";

        var network = new NetworkLocalSnapshot(
            CapturedAt: DateTimeOffset.UtcNow,
            Adapters:
            [
                new NetworkAdapterInfo(
                    Id: secretSerial,
                    Name: secretHost,
                    Description: secretPath,
                    InterfaceType: "Ethernet",
                    IsUp: true,
                    SpeedBitsPerSecond: 1_000_000_000,
                    DhcpEnabled: true,
                    IPv4Addresses: [secretIp],
                    IPv6Addresses: [],
                    Gateways: ["192.0.2.1"],
                    DnsServers: ["198.51.100.1"]),
            ],
            Proxy: new ProxyConfigSnapshot(
                ProxyEnabled: true,
                ProxyServer: $"{secretIp}:8080",
                ProxyOverride: secretHost,
                AutoConfigUrl: $"http://{secretHost}/wpad.dat",
                AutoDetect: false,
                EnvProxyVariables: [],
                HasSuspiciousProxy: true,
                SuspiciousReason: secretUser),
            Hosts: new HostsSnapshot(
                Readable: true,
                TotalActiveEntries: 1,
                Entries: [new HostsEntry(1, secretIp, [secretHost], IsSuspicious: true, Reason: secretPath)],
                Error: null,
                SuspiciousTotal: 1),
            Connections:
            [
                new NetworkConnectionRow("TCP", "0.0.0.0", 443, secretIp, 50000, "ESTABLISHED", 1234, secretUser, secretPath),
            ],
            ListeningCount: 3,
            EstablishedCount: 7);

        var hardware = new HardwareSnapshot(
            CapturedAt: DateTimeOffset.UtcNow,
            Cpu: new CpuInfo($"CPU {secretHost}", "Vendor", 8, 16, 4000, 3200, "x64"),
            Memory: new MemorySnapshot(16_000_000_000, 8_000_000_000, 8_000_000_000, []),
            Gpus: [new GpuInfo(secretSerial, "GPUVendor", 4_000_000_000, "1.0", "OK")],
            Motherboard: new MotherboardInfo("Board", secretHost, "BIOS", secretSerial, "2026-01-01"),
            Disks:
            [
                new DiskHealthInfo(
                    DeviceId: secretSerial,
                    FriendlyName: secretPath,
                    MediaType: "NVMe",
                    BusType: "NVMe",
                    SizeBytes: 512_000_000_000,
                    Health: HardwareHealthLevel.Healthy,
                    OperationalStatus: "OK",
                    Reliability: new DiskReliabilityInfo(secretSerial, 42, 3, 1000, 0, 0, 0, secretPath)),
            ],
            Battery: new BatteryHealthInfo(true, secretSerial, "Li-ion", 85, "AC", 50000, 46000, 92.0, 40, 12000, Note: secretPath),
            HasDeepStorageData: true);

        var defender = DefenderExclusionPolicy.Audit([secretPath], [], []);
        var summary = SystemAuditSummaryBuilder.Build(
            defenderExclusions: defender,
            network: network,
            hardware: hardware);

        // Even if a caller injected sensitive text into ReasonKeys, ToSanitizedJson redacts it.
        var injected = summary with { ReasonKeys = [.. summary.ReasonKeys, $"note {secretPath} for {secretUser}"] };
        var json = SystemAuditSummaryBuilder.ToSanitizedJson(
            injected,
            indented: true,
            userName: secretUser,
            userProfilePath: @"C:\Users\secret_alice");

        Assert.DoesNotContain(secretUser, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretHost, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretSerial, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretPath, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretIp, json, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("risk", doc.RootElement.GetProperty("overallTone").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    private static FirewallAuditSnapshot CreateFirewallSnapshot(
        bool readable,
        bool truncated,
        int highRisk,
        int mediumRisk,
        bool enabledAll)
    {
        var rules = new List<FirewallRuleEntry>();
        for (var i = 0; i < highRisk; i++)
        {
            rules.Add(new FirewallRuleEntry(
                $"High-{i}", "", "", null, null, "TCP", "*", "*", "*", "*",
                FirewallDirection.Inbound, FirewallAction.Allow, true, [FirewallProfileKind.Public],
                IsProtected: false, RiskLevel: FirewallRiskLevel.High));
        }

        for (var i = 0; i < mediumRisk; i++)
        {
            rules.Add(new FirewallRuleEntry(
                $"Med-{i}", "", "", null, null, "TCP", "8080", "*", "*", "*",
                FirewallDirection.Inbound, FirewallAction.Allow, true, [FirewallProfileKind.Public],
                IsProtected: false, RiskLevel: FirewallRiskLevel.Medium));
        }

        return new FirewallAuditSnapshot(
            CapturedAtUtc: DateTimeOffset.UtcNow,
            Readable: readable,
            HasElevatedAccess: false,
            Profiles:
            [
                new FirewallProfileStatus(FirewallProfileKind.Domain, enabledAll, FirewallAction.Block, FirewallAction.Allow, false, false),
                new FirewallProfileStatus(FirewallProfileKind.Private, enabledAll, FirewallAction.Block, FirewallAction.Allow, false, false),
                new FirewallProfileStatus(FirewallProfileKind.Public, enabledAll, FirewallAction.Block, FirewallAction.Allow, false, false),
            ],
            Rules: rules,
            TotalRuleCount: rules.Count,
            Truncated: truncated);
    }

    private static NetworkLocalSnapshot CreateNetworkSnapshot(
        bool suspiciousProxy,
        string? autoConfigUrl,
        int suspiciousHosts)
    {
        var hostEntries = Enumerable.Range(0, suspiciousHosts)
            .Select(i => new HostsEntry(i + 1, "127.0.0.1", ["update.microsoft.com"], IsSuspicious: true, Reason: "Redirects"))
            .ToList();

        return new NetworkLocalSnapshot(
            CapturedAt: DateTimeOffset.UtcNow,
            Adapters:
            [
                new NetworkAdapterInfo("a1", "Ethernet", "Realtek PCIe", "Ethernet", true, 1_000_000_000, true, ["192.168.1.10"], [], ["192.168.1.1"], ["1.1.1.1"]),
            ],
            Proxy: new ProxyConfigSnapshot(suspiciousProxy, null, null, autoConfigUrl, false, [], suspiciousProxy, suspiciousProxy ? "LoopbackProxy" : null),
            Hosts: new HostsSnapshot(true, hostEntries.Count, hostEntries, null, hostEntries.Count),
            Connections: [],
            ListeningCount: 2,
            EstablishedCount: 4);
    }

    private static HardwareSnapshot CreateHardwareSnapshot(
        HardwareHealthLevel diskHealth,
        double batteryHealth,
        int diskTemp,
        int diskWear) =>
        new(
            CapturedAt: DateTimeOffset.UtcNow,
            Cpu: new CpuInfo("CPU", "Vendor", 8, 16, 4000, 3500, "x64"),
            Memory: new MemorySnapshot(16_000_000_000, 8_000_000_000, 8_000_000_000, []),
            Gpus: [],
            Motherboard: new MotherboardInfo("Board", "Model", "BIOS", "1.0", "2026-01-01"),
            Disks:
            [
                new DiskHealthInfo(
                    "disk-0", "SSD", "NVMe", "NVMe", 512_000_000_000, diskHealth,
                    diskHealth == HardwareHealthLevel.Healthy ? "OK" : "Degraded",
                    new DiskReliabilityInfo("disk-0", diskTemp, diskWear, 500, 0, 0, 0, "Storage")),
            ],
            Battery: new BatteryHealthInfo(true, "BAT0", "Li-ion", 80, "AC", 50000, 46000, batteryHealth, 50, 12000),
            HasDeepStorageData: true);
}
