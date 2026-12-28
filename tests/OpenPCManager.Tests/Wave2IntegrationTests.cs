using System.Text.Json;
using OpenPCManager.Cli;
using OpenPCManager.Core;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Security;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave2IntegrationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("opcm-w2-int-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void ReadOnlyPcctlService_Wave2Tools_ReturnRedactedJson()
    {
        var scanner = new Scanner(new FakeReader(), _ => null, TimeProvider.System);
        var store = new SnapshotStore(Path.Combine(_root.FullName, "snaps"), TimeProvider.System, _ => null);
        var svc = new ReadOnlyPcctlService(
            scanner,
            store,
            [],
            "S-1-5-21-test",
            "Alice",
            defenderEventLogReader: new FakeEventsReader(),
            persistenceAuditor: new FakePersistenceAuditor(),
            powerDiagReader: new FakePowerReader());

        var ev = svc.GetDefenderEvents(10, TestContext.Current.CancellationToken);
        Assert.True(ev.Ok);
        Assert.DoesNotContain("Alice", ev.JsonPayload!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Bob", ev.JsonPayload!, StringComparison.OrdinalIgnoreCase);
        using (var doc = JsonDocument.Parse(ev.JsonPayload!))
        {
            Assert.Equal("defender_events", doc.RootElement.GetProperty("kind").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("asrBlockCount").GetInt32());
        }

        var pers = svc.GetPersistenceAudit(TestContext.Current.CancellationToken);
        Assert.True(pers.Ok);
        using (var doc = JsonDocument.Parse(pers.JsonPayload!))
        {
            Assert.Equal("persistence_audit", doc.RootElement.GetProperty("kind").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("ifeoCount").GetInt32());
            Assert.Equal(1, doc.RootElement.GetProperty("nonMicrosoftRootCertCount").GetInt32());
        }

        var pwr = svc.GetPowerDiagnostics(TestContext.Current.CancellationToken);
        Assert.True(pwr.Ok);
        using (var doc = JsonDocument.Parse(pwr.JsonPayload!))
        {
            Assert.Equal("power_diagnostics", doc.RootElement.GetProperty("kind").GetString());
            Assert.Equal("Balanced", doc.RootElement.GetProperty("activeScheme").GetProperty("friendlyName").GetString());
        }

        var audit = svc.GetSystemAudit(TestContext.Current.CancellationToken);
        Assert.True(audit.Ok);
        Assert.DoesNotContain("Alice", audit.JsonPayload!, StringComparison.OrdinalIgnoreCase);

        Assert.False(svc.GetDefenderEvents(0, TestContext.Current.CancellationToken).Ok);
        Assert.False(svc.GetDefenderEvents(999, TestContext.Current.CancellationToken).Ok);
    }

    [Fact]
    public void CliRunner_SupportsAuditSubcommand()
    {
        var scanner = new Scanner(new FakeReader(), _ => null, TimeProvider.System);
        var store = new SnapshotStore(Path.Combine(_root.FullName, "snaps2"), TimeProvider.System, _ => null);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var runner = new CliRunner(scanner, store, [], "S-1-5-21-test", "Alice", stdout, stderr);

        var code = runner.Run(["audit"], TestContext.Current.CancellationToken);
        Assert.Equal(CliRunner.Ok, code);
        Assert.Empty(stderr.ToString());
        using var doc = JsonDocument.Parse(stdout.ToString());
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    [Fact]
    public void Wave2ReviewFixes_Enforce83RejectionUnderscoreRedactionAndNoFalseGoodAudit()
    {
        // DeepSeek P1-1: 8.3 short names and trailing dots/spaces rejected
        var env = new CustomCacheRuleEnvironment(@"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData", @"C:\Users\Alice", @"C:\Users\Alice\AppData\Local", @"C:\Users\Alice\AppData\Roaming");
        Assert.False(CustomCacheRulePolicy.ValidateFolder(@"C:\PROGRA~1\Vendor\App\Cache", env).IsValid);
        Assert.False(CustomCacheRulePolicy.ValidateFolder(@"C:\Windows.\System32\App\Cache", env).IsValid);
        Assert.False(CustomCacheRulePolicy.ValidateFolder(@"C:\Users\Alice\DOCUME~1\App\Cache", env).IsValid);

        // DeepSeek P2-2: underscore-prefixed Windows user paths redacted
        var redacted = ConfigTransferService.RedactText(@"file:_C:\Users\Bob\secret.txt");
        Assert.DoesNotContain("Bob", redacted, StringComparison.OrdinalIgnoreCase);

        // Codex P1-4: unknown check prevents overall Good tone
        var summary = SystemAuditSummaryBuilder.Build(
            securityChecks: [new SecurityCheck("av", CheckState.Good, ""), new SecurityCheck("fw", CheckState.Unknown, "")]);
        Assert.NotEqual(AuditStatusTone.Good, summary.OverallTone);
        Assert.NotEmpty(summary.ReasonKeys);
    }

    private sealed class FakeReader : IFileReader
    {
        public RootState Probe(string path) => RootState.Missing;
        public IReadOnlyList<DirectoryEntry> List(string directory) => [];
        public FileFacts Identify(string path) => throw new FileNotFoundException(path);
    }

    private sealed class FakeEventsReader : IDefenderEventLogReader
    {
        public Task<DefenderEventLogSnapshot> ReadRecentAsync(int maxEvents = 100, CancellationToken cancel = default) =>
            Task.FromResult(new DefenderEventLogSnapshot(
                true, false,
                [new DefenderEventEntry(1, 1121, DefenderEventKind.AsrBlock, DateTimeOffset.UtcNow, "Warning", @"Blocked C:\Users\Bob\evil.exe for Alice", "evil.exe", null, "56a863a9-875e-4185-98a7-b882c64b5ce5")],
                DateTimeOffset.UtcNow));
    }

    private sealed class FakePersistenceAuditor : IPersistenceAuditor
    {
        public Task<PersistenceAuditSnapshot> AuditAsync(int maxExtensions = 500, CancellationToken cancel = default) =>
            Task.FromResult(new PersistenceAuditSnapshot(
                DateTimeOffset.UtcNow,
                [new IfeoEntry("notepad.exe", @"C:\debug.exe", false, @"HKLM\...\notepad.exe")], true,
                [new RootCertAuditEntry("LocalMachine", "CN=CustomCA", "CN=CustomCA", "AABB", "Custom", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), true, false, false)], true,
                [new BrowserExtensionEntry("Edge", "Default", "ext1", "1.0", "Alice Ext", ["tabs"], @"C:\Users\Alice\ext\manifest.json", false)], true));
    }

    private sealed class FakePowerReader : IPowerDiagReader
    {
        public Task<PowerDiagnosticsSnapshot> ReadAsync(CancellationToken cancel = default) =>
            Task.FromResult(new PowerDiagnosticsSnapshot(
                DateTimeOffset.UtcNow,
                new PowerSchemeInfo(Guid.NewGuid(), "Balanced", true), true,
                ["Wake Source Count - 0"], "Wake Source Count - 0", true,
                [new SleepStateInfo("Standby (S3)", true)], "Standby (S3)", true));
    }
}
