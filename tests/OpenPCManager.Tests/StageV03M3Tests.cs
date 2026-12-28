using System.Diagnostics;
using System.IO.Pipelines;
using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenPCManager.Cli;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Services;
using OpenPCManager.Core.Space;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class StageV03M3Tests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-mcp-");

    private static readonly ScanRule[] Rules =
    [
        new("low", Risk.Low, false, @"%Home%\low"),
        new("review", Risk.Review, true, @"%Home%\review"),
        new("protected", Risk.Protected, false, @"%Home%\protected"),
    ];

    private static readonly string[] ExpectedTools =
    [
        "get_system_health",
        "list_clean_rules",
        "list_recent_scans",
        "run_clean_scan",
        "inspect_clean_candidate",
        "propose_clean_plan",
        "list_startup_items",
        "list_installed_apps",
        "get_network_status",
        "get_hardware_health",
        "get_defender_exclusions",
        "get_firewall_summary",
        "get_defender_events",
        "get_persistence_audit",
        "get_power_diagnostics",
        "get_system_audit",
    ];

    public StageV03M3Tests()
    {
        Write(@"low\Mallory-notes.tmp", 128);
        Write(@"review\big.bin", 512);
        Write(@"protected\keep.dat", 64);
    }

    public void Dispose() => _root.Delete(recursive: true);

    private void Write(string relative, int bytes)
    {
        var path = Path.Combine(_root.FullName, "home", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    private string HomePath(string token) =>
        token == "%Home%" ? Path.Combine(_root.FullName, "home") : "";

    private ReadOnlyPcctlService CreateService(string userId = "S-1-test", TimeProvider? clock = null)
    {
        var tp = clock ?? TimeProvider.System;
        var home = Path.Combine(_root.FullName, "home");
        var scans = Path.Combine(_root.FullName, "scans");
        return new ReadOnlyPcctlService(
            new Scanner(new FileReader(), t => t == "%Home%" ? home : null, tp),
            new SnapshotStore(scans, tp, t => t == "%Home%" ? home : null),
            Rules,
            userId,
            "Mallory",
            new FakeSecurityReader(),
            new FakeSystemMeter(),
            new FakeStartupReader(),
            new FakeInstalledAppReader(),
            tp,
            networkReader: new FakeNetworkReader(),
            hardwareReader: new FakeHardwareReader());
    }

    [Fact]
    public async Task McpServer_ExposesExactEightReadOnlyTools_AndRedactsAllOutputs()
    {
        var ct = TestContext.Current.CancellationToken;
        var allResponses = new List<string>();
        var service = CreateService();

        // Seed another user's scan to confirm list_recent_scans isolates by user SID.
        var otherUserScan = CreateService("S-1-other").RunCleanScan(ct);
        var otherScanId = JsonDocument.Parse(otherUserScan.JsonPayload!).RootElement.GetProperty("scanId").GetString()!;

        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var serverTask = PcctlMcpServer.RunStreamAsync(
            service,
            clientToServer.Reader.AsStream(),
            serverToClient.Writer.AsStream(),
            serverCts.Token);

        await using var client = await McpClient.CreateAsync(
            new StreamClientTransport(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream()),
            cancellationToken: ct);

        try
        {
            Assert.Equal(PcctlMcpServer.ServerName, client.ServerInfo?.Name);
            Assert.Equal(PcctlMcpServer.ServerVersion, client.ServerInfo?.Version);
            Assert.Contains("read-only", client.ServerInstructions, StringComparison.OrdinalIgnoreCase);

            var tools = await client.ListToolsAsync(cancellationToken: ct);
            Assert.Equal(ExpectedTools.Order(), tools.Select(t => t.Name).Order());
            foreach (var tool in tools)
            {
                var annotations = tool.ProtocolTool.Annotations;
                Assert.NotNull(annotations);
                Assert.True(annotations.ReadOnlyHint, $"Tool {tool.Name} must set ReadOnlyHint=true.");
                Assert.False(annotations.DestructiveHint, $"Tool {tool.Name} must set DestructiveHint=false.");
                Assert.False(annotations.OpenWorldHint, $"Tool {tool.Name} must set OpenWorldHint=false.");
            }

            async Task<(bool IsError, string Text)> Call(string name, IReadOnlyDictionary<string, object?>? args = null)
            {
                var result = await client.CallToolAsync(name, args, cancellationToken: ct);
                var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
                allResponses.Add(text);
                return (result.IsError == true, text);
            }

            // 1. get_system_health
            var (healthErr, healthText) = await Call("get_system_health");
            Assert.False(healthErr);
            using (var doc = JsonDocument.Parse(healthText))
            {
                Assert.Equal("system_health", doc.RootElement.GetProperty("kind").GetString());
                Assert.Equal(1, doc.RootElement.GetProperty("recentThreatCount").GetInt32());
                Assert.True(doc.RootElement.GetProperty("securityChecks").GetArrayLength() > 0);
                Assert.Equal(25.5, doc.RootElement.GetProperty("resources").GetProperty("cpuPercent").GetDouble());
            }

            // 2. list_clean_rules
            var (rulesErr, rulesText) = await Call("list_clean_rules");
            Assert.False(rulesErr);
            using (var doc = JsonDocument.Parse(rulesText))
            {
                Assert.Equal("clean_rules", doc.RootElement.GetProperty("kind").GetString());
                Assert.Equal(Rules.Length, doc.RootElement.GetProperty("count").GetInt32());
            }

            // 3. run_clean_scan
            var (scanErr, scanText) = await Call("run_clean_scan");
            Assert.False(scanErr);
            string scanId;
            string lowId;
            string reviewId;
            string protectedId;
            using (var doc = JsonDocument.Parse(scanText))
            {
                Assert.Equal("scan", doc.RootElement.GetProperty("kind").GetString());
                scanId = doc.RootElement.GetProperty("scanId").GetString()!;
                var candidates = doc.RootElement.GetProperty("candidates").EnumerateArray().ToList();
                lowId = candidates.Single(c => c.GetProperty("ruleId").GetString() == "low").GetProperty("id").GetString()!;
                reviewId = candidates.Single(c => c.GetProperty("ruleId").GetString() == "review").GetProperty("id").GetString()!;
                protectedId = candidates.Single(c => c.GetProperty("ruleId").GetString() == "protected").GetProperty("id").GetString()!;
            }

            // 4. list_recent_scans isolates current user's scan from other user's scan.
            var (recentErr, recentText) = await Call("list_recent_scans", new Dictionary<string, object?> { ["limit"] = 10 });
            Assert.False(recentErr);
            using (var doc = JsonDocument.Parse(recentText))
            {
                var ids = doc.RootElement.GetProperty("scans").EnumerateArray()
                    .Select(s => s.GetProperty("scanId").GetString()).ToList();
                Assert.Contains(scanId, ids);
                Assert.DoesNotContain(otherScanId, ids);
            }

            // 5. inspect_clean_candidate defaults to null paths and redacts username when requested.
            var (inspectErr, inspectText) = await Call("inspect_clean_candidate", new Dictionary<string, object?>
            {
                ["scanId"] = scanId,
                ["candidateId"] = lowId,
            });
            Assert.False(inspectErr);
            using (var doc = JsonDocument.Parse(inspectText))
            {
                Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("files")[0].GetProperty("path").ValueKind);
            }

            var (inspectPathsErr, inspectPathsText) = await Call("inspect_clean_candidate", new Dictionary<string, object?>
            {
                ["scanId"] = scanId,
                ["candidateId"] = lowId,
                ["includePaths"] = true,
            });
            Assert.False(inspectPathsErr);
            using (var doc = JsonDocument.Parse(inspectPathsText))
            {
                Assert.Equal(@"%Home%\low\<user>-notes.tmp", doc.RootElement.GetProperty("files")[0].GetProperty("path").GetString());
            }

            // 6. propose_clean_plan produces JSON directly openable by PlanFile.Open.
            var (planErr, planText) = await Call("propose_clean_plan", new Dictionary<string, object?>
            {
                ["scanId"] = scanId,
                ["freeGb"] = 1.0,
            });
            Assert.False(planErr);
            var planPath = Path.Combine(_root.FullName, "mcp-plan.json");
            File.WriteAllText(planPath, planText);
            var store = new SnapshotStore(Path.Combine(_root.FullName, "scans"), TimeProvider.System, t => t == "%Home%" ? HomePath(t) : null);
            var opened = PlanFile.Open(planPath, store, Rules, "S-1-test");
            Assert.Equal(PlanFileProblem.None, opened.Problem);
            Assert.NotNull(opened.Plan);
            Assert.Equal(["low"], opened.Plan.Entries.Select(e => e.Id));

            // Offline + network review candidate, unknown id, and protected id must fail with IsError=true.
            var (offlineErr, _) = await Call("propose_clean_plan", new Dictionary<string, object?>
            {
                ["scanId"] = scanId,
                ["includeCandidateIds"] = new[] { reviewId },
                ["offline"] = true,
            });
            Assert.True(offlineErr);

            var (protectedErr, _) = await Call("propose_clean_plan", new Dictionary<string, object?>
            {
                ["scanId"] = scanId,
                ["includeCandidateIds"] = new[] { protectedId },
            });
            Assert.True(protectedErr);

            var (unknownErr, _) = await Call("propose_clean_plan", new Dictionary<string, object?>
            {
                ["scanId"] = scanId,
                ["includeCandidateIds"] = new[] { "c-0000000000" },
            });
            Assert.True(unknownErr);

            // 7. list_startup_items omits raw commands, locations, and task paths.
            var (stErr, stText) = await Call("list_startup_items", new Dictionary<string, object?> { ["scope"] = "currentUser" });
            Assert.False(stErr);
            using (var doc = JsonDocument.Parse(stText))
            {
                Assert.Equal(1, doc.RootElement.GetProperty("totalCount").GetInt32());
                var item = doc.RootElement.GetProperty("items")[0];
                Assert.Equal("<user> Helper", item.GetProperty("name").GetString());
                Assert.False(item.TryGetProperty("command", out _));
                Assert.False(item.TryGetProperty("location", out _));
                Assert.False(item.TryGetProperty("taskPath", out _));
            }

            var (stAllErr, stAllText) = await Call("list_startup_items", new Dictionary<string, object?> { ["scope"] = "all" });
            Assert.False(stAllErr);
            using (var doc = JsonDocument.Parse(stAllText))
            {
                Assert.Equal(2, doc.RootElement.GetProperty("totalCount").GetInt32());
            }

            // 8. list_installed_apps omits install folders, uninstall commands, and icon paths.
            var (appErr, appText) = await Call("list_installed_apps", new Dictionary<string, object?> { ["query"] = "Studio" });
            Assert.False(appErr);
            using (var doc = JsonDocument.Parse(appText))
            {
                Assert.Equal(1, doc.RootElement.GetProperty("totalCount").GetInt32());
                var app = doc.RootElement.GetProperty("apps")[0];
                Assert.Equal("<user> Studio", app.GetProperty("name").GetString());
                Assert.Equal("<user> Labs", app.GetProperty("publisher").GetString());
                Assert.False(app.TryGetProperty("installLocation", out _));
                Assert.False(app.TryGetProperty("uninstallCommand", out _));
                Assert.False(app.TryGetProperty("quietUninstallCommand", out _));
                Assert.False(app.TryGetProperty("helpLink", out _));
                Assert.False(app.TryGetProperty("iconLocation", out _));
            }

            // 9. get_network_status stays strictly offline and hides raw proxy credentials/URLs.
            var (netErr, netText) = await Call("get_network_status");
            Assert.False(netErr);
            using (var doc = JsonDocument.Parse(netText))
            {
                Assert.Equal("network_status", doc.RootElement.GetProperty("kind").GetString());
                Assert.Equal(12, doc.RootElement.GetProperty("establishedCount").GetInt32());
                Assert.False(doc.RootElement.GetProperty("proxy").TryGetProperty("proxyServer", out _));
                Assert.False(doc.RootElement.GetProperty("proxy").TryGetProperty("autoConfigUrl", out _));
                Assert.Equal("<user>-WiFi", doc.RootElement.GetProperty("adapters")[0].GetProperty("name").GetString());
            }

            // 10. get_hardware_health stays driverless and redacts usernames.
            var (hwErr, hwText) = await Call("get_hardware_health");
            Assert.False(hwErr);
            using (var doc = JsonDocument.Parse(hwText))
            {
                Assert.Equal("hardware_health", doc.RootElement.GetProperty("kind").GetString());
                Assert.Equal("healthy", doc.RootElement.GetProperty("overallHealth").GetString());
                Assert.Equal("<user> Workstation", doc.RootElement.GetProperty("motherboard").GetProperty("product").GetString());
                Assert.Equal(92, doc.RootElement.GetProperty("battery").GetProperty("healthPercent").GetDouble());
            }

            // Redaction invariant across every response.
            Assert.All(allResponses, text =>
            {
                Assert.DoesNotContain("Mallory", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(_root.Name, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(_root.FullName, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(@"C:\Program Files\SecretApp", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("--silent-secret", text, StringComparison.OrdinalIgnoreCase);
            });
        }
        finally
        {
            await clientToServer.Writer.CompleteAsync();
            await serverToClient.Reader.CompleteAsync();
            serverCts.Cancel();
            try
            {
                await serverTask;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    [Fact]
    public void SnapshotStore_ListFor_FiltersExpiredTamperedAndOtherUsers_AndOrdersNewestFirst()
    {
        var start = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var clock = new MutableClock(start);
        var home = Path.Combine(_root.FullName, "home");
        var scans = Path.Combine(_root.FullName, "listfor-scans");
        var store = new SnapshotStore(scans, clock, t => t == "%Home%" ? home : null);
        var scanner = new Scanner(new FileReader(), t => t == "%Home%" ? home : null, clock);

        var oldScan = scanner.Scan(Rules, "S-1-alice", ScanRules.Version, TestContext.Current.CancellationToken);
        store.Save(oldScan);

        clock.Advance(TimeSpan.FromDays(8)); // oldScan is now expired (> 7 days)
        var s1 = scanner.Scan(Rules, "S-1-alice", ScanRules.Version, TestContext.Current.CancellationToken);
        store.Save(s1);

        clock.Advance(TimeSpan.FromMinutes(1));
        var other = scanner.Scan(Rules, "S-1-bob", ScanRules.Version, TestContext.Current.CancellationToken);
        store.Save(other);

        clock.Advance(TimeSpan.FromMinutes(1));
        var tampered = scanner.Scan(Rules, "S-1-alice", ScanRules.Version, TestContext.Current.CancellationToken);
        store.Save(tampered);
        var tamperedPath = Path.Combine(scans, tampered.ScanId.ToString("N") + ".json");
        File.WriteAllText(tamperedPath, File.ReadAllText(tamperedPath).Replace("\"Risk\":\"Review\"", "\"Risk\":\"Low\""));

        clock.Advance(TimeSpan.FromMinutes(1));
        var s2 = scanner.Scan(Rules, "S-1-alice", ScanRules.Version, TestContext.Current.CancellationToken);
        store.Save(s2);

        var listed = store.ListFor("S-1-alice", Rules, maxCount: 10);
        Assert.Equal([s2.ScanId, s1.ScanId], listed.Select(s => s.ScanId));

        var limited = store.ListFor("S-1-alice", Rules, maxCount: 1);
        Assert.Equal([s2.ScanId], limited.Select(s => s.ScanId));
    }

    [Fact]
    public async Task PcctlExe_McpProcess_RejectsBadArgs_AndCompletesStdioHandshake()
    {
        var ct = TestContext.Current.CancellationToken;
        var exe = FindPcctlExe();

        foreach (var badArgs in new[] { new[] { "mcp", "--port", "8080" }, new[] { "mcp", "--approve" } })
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in badArgs)
            {
                psi.ArgumentList.Add(arg);
            }

            using var badProc = Process.Start(psi)!;
            var stdout = await badProc.StandardOutput.ReadToEndAsync(ct);
            var stderr = await badProc.StandardError.ReadToEndAsync(ct);
            await badProc.WaitForExitAsync(ct);

            Assert.Equal(CliRunner.BadArguments, badProc.ExitCode);
            Assert.Equal("", stdout);
            Assert.False(string.IsNullOrWhiteSpace(stderr));
        }

        var stderrLines = new List<string>();
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "pcctl-mcp-test",
            Command = exe,
            Arguments = ["mcp"],
            StandardErrorLines = line => stderrLines.Add(line),
        });

        await using (var client = await McpClient.CreateAsync(transport, cancellationToken: ct))
        {
            Assert.Equal(PcctlMcpServer.ServerName, client.ServerInfo?.Name);
            var tools = await client.ListToolsAsync(cancellationToken: ct);
            Assert.Equal(ExpectedTools.Order(), tools.Select(t => t.Name).Order());
            Assert.All(tools, t =>
            {
                Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint);
                Assert.False(t.ProtocolTool.Annotations?.DestructiveHint);
            });

            var result = await client.CallToolAsync("list_clean_rules", cancellationToken: ct);
            Assert.NotEqual(true, result.IsError);
            var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
            using var doc = JsonDocument.Parse(text);
            Assert.Equal("clean_rules", doc.RootElement.GetProperty("kind").GetString());
            Assert.True(doc.RootElement.GetProperty("count").GetInt32() > 0);
        }

        Assert.Empty(stderrLines);
    }

    [Fact]
    public void ReadOnlyMcpTypes_NeverReferenceMutationOrApprovalApis()
    {
        var forbiddenTypes = new HashSet<Type>
        {
            typeof(ApprovalGate),
            typeof(IFileCleaner),
            typeof(IRecycleBinMover),
            typeof(IStartupWriter),
            typeof(IUninstallLauncher),
            typeof(IHelperTransport),
            typeof(HelperEngine),
            typeof(INetworkRepairService),
            typeof(NetworkFixEngine),
            typeof(IDefenderPolicyWriter),
            typeof(IFirewallAuditor),
            typeof(IThirdPartyServiceManager),
        };

        foreach (var type in new[] { typeof(ReadOnlyPcctlService), typeof(PcctlMcpServer) })
        {
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            var referenced = type.GetConstructors(flags).SelectMany(c => c.GetParameters()).Select(p => p.ParameterType)
                .Concat(type.GetFields(flags).Select(f => f.FieldType))
                .Concat(type.GetMethods(flags).SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)));

            foreach (var refType in referenced)
            {
                Assert.DoesNotContain(refType, forbiddenTypes);
            }
        }
    }

    private static string FindPcctlExe()
    {
        var direct = Path.Combine(AppContext.BaseDirectory, "pcctl.exe");
        if (File.Exists(direct))
        {
            return direct;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var slnx = Path.Combine(dir.FullName, "OpenPCManager.slnx");
            if (File.Exists(slnx))
            {
                foreach (var config in new[] { "Release", "Debug" })
                {
                    var candidate = Path.Combine(dir.FullName, "src", "OpenPCManager.Cli", "bin", config, "net11.0-windows", "pcctl.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        throw new FileNotFoundException("pcctl.exe was not found in test output or src/OpenPCManager.Cli/bin.");
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class FakeSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new()
        {
            Antivirus = [new("Mallory AV", AntivirusState.On, true)],
            AntivirusHealthy = true,
            FirewallHealthy = true,
            SmartScreen = true,
            Uac = true,
            DaysSinceUpdate = 3,
            SecureBoot = true,
            RemoteDesktop = false,
            Threats = [new(DateTimeOffset.UtcNow.AddDays(-1), "TestThreat")],
        };
    }

    private sealed class FakeSystemMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(25.5, 4_000_000_000, 16_000_000_000, 100_000_000_000, 512_000_000_000, 1024, 512);
    }

    private sealed class FakeStartupReader : IStartupReader
    {
        public IReadOnlyList<StartupEntry> ListAll() =>
        [
            new(
                "st-0123456789abcdef",
                "Mallory Helper",
                @"C:\Users\Mallory\AppData\Local\helper.exe --secret",
                StartupSourceKind.RegistryCurrentUserRun,
                StartupScope.CurrentUser,
                StartupEntryState.Enabled,
                IsProtected: false,
                RequiresElevation: false,
                Location: @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
                ValueName: "MalloryHelper",
                TaskPath: @"\MalloryTask"),
            new(
                "st-fedcba9876543210",
                "System Audio",
                @"C:\Program Files\Audio\svc.exe",
                StartupSourceKind.RegistryMachineRun,
                StartupScope.Machine,
                StartupEntryState.Enabled,
                IsProtected: true,
                RequiresElevation: true,
                Location: @"HKLM\Software\Microsoft\Windows\CurrentVersion\Run",
                ValueName: "SystemAudio"),
        ];
    }

    private sealed class FakeInstalledAppReader : IInstalledAppReader
    {
        public IReadOnlyList<InstalledSoftware> ListAll() =>
        [
            new(
                "app-0123456789abcdef",
                "Mallory Studio",
                "Mallory Labs",
                "2.1.0",
                AppInstallKind.Desktop,
                AppRegistryScope.LocalMachine64,
                500_000_000,
                new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
                @"C:\Program Files\SecretApp",
                @"C:\Program Files\SecretApp\uninstall.exe --silent-secret",
                PackageFullName: null,
                IsProtected: false,
                QuietUninstallCommand: @"C:\Program Files\SecretApp\uninstall.exe /S",
                HelpLink: "https://example.invalid/help",
                IconLocation: @"C:\Program Files\SecretApp\app.ico,0"),
        ];
    }

    private sealed class FakeNetworkReader : INetworkDiagnosticsReader
    {
        public NetworkLocalSnapshot ReadLocalSnapshot() => new(
            DateTimeOffset.UtcNow,
            [
                new NetworkAdapterInfo(
                    "ad-1", "Mallory-WiFi", "Mallory Wireless", "Wireless80211", true, 866_000_000, true,
                    ["192.168.1.42"], [], ["192.168.1.1"], ["223.5.5.5"]),
            ],
            new ProxyConfigSnapshot(true, "http://user:secret@proxy.example:8080", null, "http://proxy.example/pac", false, ["HTTP_PROXY"], false, null),
            new HostsSnapshot(true, 1, [], null),
            [],
            ListeningCount: 5,
            EstablishedCount: 12);

        public Task<ConnectivityProbeResult> RunConnectivityProbeAsync(ConnectivityProbeRequest request, CancellationToken cancel = default) =>
            throw new InvalidOperationException("MCP get_network_status must never run outbound connectivity probes.");
    }

    private sealed class FakeHardwareReader : IHardwareReader
    {
        public HardwareSnapshot ReadBasicSnapshot() => new(
            DateTimeOffset.UtcNow,
            new CpuInfo("Sample CPU", "Contoso", 8, 16, 3600, 3200, "X64"),
            new MemorySnapshot(16L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024, []),
            [new GpuInfo("Sample GPU", "Contoso", 4L * 1024 * 1024 * 1024, "1.0.0", "OK")],
            new MotherboardInfo("Contoso", "Mallory Workstation", "Contoso", "1.0", "2026-01-01"),
            [new DiskHealthInfo("0", "Sample NVMe", "SSD", "NVMe", 512L * 1024 * 1024 * 1024, HardwareHealthLevel.Healthy, "OK")],
            new BatteryHealthInfo(true, "BAT0", "LION", 88, "AC", 50000, 46000, 92, 20, 12100));
    }
}
