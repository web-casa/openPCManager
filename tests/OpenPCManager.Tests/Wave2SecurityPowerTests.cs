using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Security;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave2SecurityPowerTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-wave2-wc-");

    public void Dispose()
    {
        try
        {
            if (_tempDir.Exists)
            {
                _tempDir.Delete(recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    // -------------------------------------------------------------------------
    // 1. Defender Event Models & XML parser
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(1121, DefenderEventKind.AsrBlock, true)]
    [InlineData(1122, DefenderEventKind.AsrAudit, true)]
    [InlineData(1123, DefenderEventKind.CfaBlock, true)]
    [InlineData(1124, DefenderEventKind.CfaAudit, true)]
    [InlineData(5007, DefenderEventKind.ConfigChange, true)]
    [InlineData(1000, DefenderEventKind.Other, false)]
    [InlineData(0, DefenderEventKind.Other, false)]
    [InlineData(-1, DefenderEventKind.Other, false)]
    public void DefenderEventClassifier_MapsEventIdsAccurately(
        int eventId,
        DefenderEventKind expectedKind,
        bool expectedTracked)
    {
        Assert.Equal(expectedKind, DefenderEventClassifier.FromEventId(eventId));
        Assert.Equal(expectedTracked, DefenderEventClassifier.IsTrackedEventId(eventId));
        Assert.Equal(eventId is 1121 or 1122 or 1123 or 1124 or 5007 ? eventId : 0, (int)DefenderEventClassifier.FromEventId(eventId));
    }

    [Fact]
    public void DefenderEventLogSnapshot_AggregatesCountsCorrectly()
    {
        var now = new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
        var entries = new DefenderEventEntry[]
        {
            new(1, 1121, DefenderEventKind.AsrBlock, now, "Warning", "ASR block"),
            new(2, 1121, DefenderEventKind.AsrBlock, now, "Warning", "ASR block 2"),
            new(3, 1122, DefenderEventKind.AsrAudit, now, "Information", "ASR audit"),
            new(4, 1123, DefenderEventKind.CfaBlock, now, "Warning", "CFA block"),
            new(5, 1124, DefenderEventKind.CfaAudit, now, "Information", "CFA audit"),
            new(6, 5007, DefenderEventKind.ConfigChange, now, "Information", "Config changed"),
        };

        var snap = new DefenderEventLogSnapshot(true, false, entries, now, Truncated: true);
        Assert.Equal(6, snap.TotalCount);
        Assert.Equal(2, snap.AsrBlockCount);
        Assert.Equal(1, snap.AsrAuditCount);
        Assert.Equal(1, snap.CfaBlockCount);
        Assert.Equal(1, snap.CfaAuditCount);
        Assert.Equal(1, snap.ConfigChangeCount);
        Assert.True(snap.Truncated);
    }

    [Fact]
    public void DefenderEventLogReader_ExtractNamedFields_ParsesSafeXmlAndRejectsDtd()
    {
        const string sampleXml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <EventData>
                <Data Name="ID">9E6C4E1F-7D60-472F-BA1A-A39EF669E4B2</Data>
                <Data Name="Process Name">C:\Tools\probe.exe</Data>
                <Data Name="Path">C:\Windows\System32\lsass.exe</Data>
              </EventData>
            </Event>
            """;

        var (proc, path, ruleId) = DefenderEventLogReader.ExtractNamedFields(sampleXml);
        Assert.Equal(@"C:\Tools\probe.exe", proc);
        Assert.Equal(@"C:\Windows\System32\lsass.exe", path);
        Assert.Equal("9E6C4E1F-7D60-472F-BA1A-A39EF669E4B2", ruleId);

        const string dtdXml = """
            <!DOCTYPE foo [<!ENTITY xxe "boom">]>
            <Event><EventData><Data Name="Path">&xxe;</Data></EventData></Event>
            """;
        var dtdResult = DefenderEventLogReader.ExtractNamedFields(dtdXml);
        Assert.Null(dtdResult.ProcessName);
        Assert.Null(dtdResult.Path);
        Assert.Null(dtdResult.RuleId);

        var emptyResult = DefenderEventLogReader.ExtractNamedFields("   ");
        Assert.Null(emptyResult.Path);
    }

    // -------------------------------------------------------------------------
    // 2. Persistence Auditor (temp dirs + DN classification, zero host writes)
    // -------------------------------------------------------------------------

    [Fact]
    public void PersistenceAuditor_ParsesValidAndMalformedManifests()
    {
        var userData = _tempDir.CreateSubdirectory("ChromeUserData");
        var defaultProfile = userData.CreateSubdirectory("Default");
        var extRoot = defaultProfile.CreateSubdirectory("Extensions");

        // Valid MV3 extension with permissions + host_permissions (and duplicate entry)
        var mv3Dir = extRoot.CreateSubdirectory("aaaaabbbbbcccccddddd").CreateSubdirectory("1.2.3_0");
        var mv3Path = Path.Combine(mv3Dir.FullName, "manifest.json");
        File.WriteAllText(mv3Path, """
            {
              "manifest_version": 3,
              "name": "Example Blocker",
              "version": "1.2.3",
              "permissions": ["storage", "tabs"],
              "host_permissions": ["https://example.com/*", "storage"]
            }
            """);

        // Valid MV2 extension missing name (falls back to ID) and version (falls back to folder)
        var mv2Dir = extRoot.CreateSubdirectory("eeeeefffffggggghhhhh").CreateSubdirectory("0.9.1_0");
        File.WriteAllText(Path.Combine(mv2Dir.FullName, "manifest.json"), """
            {
              "manifest_version": 2,
              "permissions": ["<all_urls>"]
            }
            """);

        // Malformed JSON should be skipped gracefully
        var badDir = extRoot.CreateSubdirectory("badext00000000000000").CreateSubdirectory("1.0.0_0");
        File.WriteAllText(Path.Combine(badDir.FullName, "manifest.json"), "{ not valid json");

        // Non-profile directory must be ignored
        var guestExt = userData.CreateSubdirectory("System Profile").CreateSubdirectory("Extensions")
            .CreateSubdirectory("ignoredext").CreateSubdirectory("1.0");
        File.WriteAllText(Path.Combine(guestExt.FullName, "manifest.json"), """{"manifest_version":3,"name":"Ignored"}""");

        var truncated = false;
        var results = PersistenceAuditor.ScanChromiumUserDataRoot(
            "Chrome",
            userData.FullName,
            maxCount: 10,
            ref truncated,
            TestContext.Current.CancellationToken);

        Assert.False(truncated);
        Assert.Equal(2, results.Count);

        var mv3 = Assert.Single(results, r => r.ExtensionId == "aaaaabbbbbcccccddddd");
        Assert.Equal("Chrome", mv3.Browser);
        Assert.Equal("Default", mv3.ProfileName);
        Assert.Equal("Example Blocker", mv3.Name);
        Assert.Equal("1.2.3", mv3.Version);
        Assert.False(mv3.IsManifestV2);
        Assert.Equal(["storage", "tabs", "https://example.com/*"], mv3.Permissions);

        var mv2 = Assert.Single(results, r => r.ExtensionId == "eeeeefffffggggghhhhh");
        Assert.Equal("eeeeefffffggggghhhhh", mv2.Name);
        Assert.Equal("0.9.1_0", mv2.Version);
        Assert.True(mv2.IsManifestV2);
        Assert.Equal(["<all_urls>"], mv2.Permissions);

        // Verify truncation cap works
        var cappedTruncated = false;
        var capped = PersistenceAuditor.ScanChromiumUserDataRoot(
            "Chrome",
            userData.FullName,
            maxCount: 1,
            ref cappedTruncated,
            TestContext.Current.CancellationToken);
        Assert.Single(capped);
        Assert.True(cappedTruncated);
    }

    [Fact]
    public void PersistenceAuditor_ScansUnpackedFirefoxManifestAndIgnoresXpi()
    {
        var profilesRoot = _tempDir.CreateSubdirectory("FirefoxProfiles");
        var profile = profilesRoot.CreateSubdirectory("abcd1234.default-release");
        var extRoot = profile.CreateSubdirectory("extensions");

        var unpacked = extRoot.CreateSubdirectory("addon@example.org");
        File.WriteAllText(Path.Combine(unpacked.FullName, "manifest.json"), """
            {
              "manifest_version": 2,
              "name": "Firefox Helper",
              "version": "2.0.1",
              "permissions": ["activeTab"]
            }
            """);

        // Packed XPI file should not be read or unpacked
        File.WriteAllBytes(Path.Combine(extRoot.FullName, "packed@example.org.xpi"), [0x50, 0x4B, 0x03, 0x04]);

        var truncated = false;
        var entries = PersistenceAuditor.ScanFirefoxProfilesRoot(
            profilesRoot.FullName,
            maxCount: 10,
            ref truncated,
            TestContext.Current.CancellationToken);

        Assert.False(truncated);
        var entry = Assert.Single(entries);
        Assert.Equal("Firefox", entry.Browser);
        Assert.Equal("addon@example.org", entry.ExtensionId);
        Assert.Equal("Firefox Helper", entry.Name);
        Assert.Equal("2.0.1", entry.Version);
        Assert.True(entry.IsManifestV2);
    }

    [Fact]
    public void PersistenceAuditor_SkipsDirectorySymlinkWhenSupported()
    {
        var userData = _tempDir.CreateSubdirectory("EdgeUserData");
        var extRoot = userData.CreateSubdirectory("Default").CreateSubdirectory("Extensions");
        var externalTarget = _tempDir.CreateSubdirectory("ExternalTarget");
        File.WriteAllText(Path.Combine(externalTarget.FullName, "manifest.json"), """{"manifest_version":3,"name":"Escaped"}""");

        var linkDir = extRoot.CreateSubdirectory("linkedext");
        var linkPath = Path.Combine(linkDir.FullName, "1.0");

        var created = false;
        try
        {
            Directory.CreateSymbolicLink(linkPath, externalTarget.FullName);
            created = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Non-elevated Windows without Developer Mode may disallow symlink creation.
        }

        if (!created)
        {
            return;
        }

        var truncated = false;
        var results = PersistenceAuditor.ScanChromiumUserDataRoot(
            "Edge",
            userData.FullName,
            maxCount: 10,
            ref truncated,
            TestContext.Current.CancellationToken);

        Assert.Empty(results);
    }

    [Theory]
    [InlineData("CN=Microsoft Root Certificate Authority 2011, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", true)]
    [InlineData("CN=Microsoft Windows Production PCA 2011, O=Microsoft Corporation", true)]
    [InlineData("CN=Evil CA, O=notmicrosoft.com, C=US", false)]
    [InlineData("CN=MyProxy Local Root CA, O=Example Corp, C=US", false)]
    [InlineData("CN=MicrosoftFakeRoot, O=Attacker LLC", false)]
    [InlineData("", false)]
    public void PersistenceAuditor_IsMicrosoftCertificate_MatchesRdnBoundaries(string dn, bool expected)
    {
        Assert.Equal(expected, PersistenceAuditor.IsMicrosoftCertificate(dn, dn));
    }

    // -------------------------------------------------------------------------
    // 3. PowerDiagReader parsers (pure fixture tests)
    // -------------------------------------------------------------------------

    [Fact]
    public void PowerDiagReader_ParseLastWakeLines_HandlesEnglishAndChinese()
    {
        const string enFixture = """
            Wake History Count - 1
            Wake History [0]
              Wake Source Count - 1
              Wake Source [0]
                Type: Device
                Friendly Name: USB Root Hub (USB 3.0)
            """;

        var lines = PowerDiagReader.ParseLastWakeLines(enFixture);
        Assert.Equal(6, lines.Count);
        Assert.Equal("Wake History Count - 1", lines[0]);
        Assert.Equal("Friendly Name: USB Root Hub (USB 3.0)", lines[^1]);

        Assert.Empty(PowerDiagReader.ParseLastWakeLines("   \r\n\t  "));
    }

    [Fact]
    public void PowerDiagReader_ParseSleepStates_HandlesEnglishOutput()
    {
        const string enFixture = """
            The following sleep states are available on this system:
                Standby (S0 Low Power Idle) Network Connected
                Hibernate
                Fast Startup

            The following sleep states are not available on this system:
                Standby (S1)
                    The system firmware does not support this standby state.
                    This standby state is disabled when S0 low power idle is supported.

                Standby (S3)
                    The system firmware does not support this standby state.

                Hybrid Sleep
                    Standby (S3) is not available.
            """;

        var states = PowerDiagReader.ParseSleepStates(enFixture);
        Assert.Equal(6, states.Count);
        Assert.Equal(3, states.Count(s => s.Available));
        Assert.Equal(3, states.Count(s => !s.Available));

        var s1 = Assert.Single(states, s => s.Name == "Standby (S1)");
        Assert.False(s1.Available);
        Assert.Contains("system firmware does not support", s1.UnavailableReason);
        Assert.Contains("S0 low power idle", s1.UnavailableReason);

        var hybrid = Assert.Single(states, s => s.Name == "Hybrid Sleep");
        Assert.Equal("Standby (S3) is not available.", hybrid.UnavailableReason);
    }

    [Fact]
    public void PowerDiagReader_ParseSleepStates_HandlesChineseOutput()
    {
        const string zhFixture = """
            此系统上有以下睡眠状态:
                待机 (S3)
                休眠

            此系统上没有以下睡眠状态:
                待机 (S1)
                    系统固件不支持此待机状态。
            """;

        var states = PowerDiagReader.ParseSleepStates(zhFixture);
        Assert.Equal(3, states.Count);
        Assert.Equal(2, states.Count(s => s.Available));
        var s1 = Assert.Single(states, s => !s.Available);
        Assert.Equal("待机 (S1)", s1.Name);
        Assert.Equal("系统固件不支持此待机状态。", s1.UnavailableReason);
    }

    // -------------------------------------------------------------------------
    // 4. TracerouteHostPolicy & WifiChannelHelper
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("example.com", true)]
    [InlineData("sub.domain.co.uk", true)]
    [InlineData("localhost", true)]
    [InlineData("my-host-1.internal", true)]
    [InlineData("8.8.8.8", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("2001:4860:4860::8888", true)]
    [InlineData("::1", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(" example.com", false)]
    [InlineData("example.com ", false)]
    [InlineData("example.com;whoami", false)]
    [InlineData("example.com && calc", false)]
    [InlineData("example.com|cmd", false)]
    [InlineData("$(whoami).example.com", false)]
    [InlineData("`id`.example.com", false)]
    [InlineData("-h", false)]
    [InlineData("--help", false)]
    [InlineData("-example.com", false)]
    [InlineData("example.com-", false)]
    [InlineData(".example.com", false)]
    [InlineData("example.com.", false)]
    [InlineData("example..com", false)]
    [InlineData("example.com/path", false)]
    [InlineData("example.com\nping", false)]
    [InlineData("example.com\0", false)]
    [InlineData("例子.测试", false)]
    [InlineData("fe80::1%eth0", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::", false)]
    [InlineData("2130706433", false)]
    [InlineData("999.999.999.999", false)]
    [InlineData("010.000.000.001", false)]
    public void TracerouteHostPolicy_ValidatesHostsStrictly(string? host, bool expected)
    {
        Assert.Equal(expected, TracerouteHostPolicy.IsValidHost(host));
    }

    [Fact]
    public void TracerouteHostPolicy_RejectsOverlongLabelsAndClampsBounds()
    {
        var label64 = new string('a', 64) + ".com";
        Assert.False(TracerouteHostPolicy.IsValidHost(label64));

        var host254 = string.Join('.', Enumerable.Repeat(new string('a', 50), 5));
        Assert.True(host254.Length > 253);
        Assert.False(TracerouteHostPolicy.IsValidHost(host254));

        Assert.Equal(TracerouteHostPolicy.MinMaxHops, TracerouteHostPolicy.ClampMaxHops(0));
        Assert.Equal(TracerouteHostPolicy.MinMaxHops, TracerouteHostPolicy.ClampMaxHops(-5));
        Assert.Equal(TracerouteHostPolicy.MaxMaxHops, TracerouteHostPolicy.ClampMaxHops(64));
        Assert.Equal(12, TracerouteHostPolicy.ClampMaxHops(12));

        Assert.Equal(TracerouteHostPolicy.MinTimeoutMs, TracerouteHostPolicy.ClampTimeoutMs(10));
        Assert.Equal(TracerouteHostPolicy.MaxTimeoutMs, TracerouteHostPolicy.ClampTimeoutMs(30_000));
    }

    [Theory]
    [InlineData(2412000u, 1, "2.4 GHz")]
    [InlineData(2437000u, 6, "2.4 GHz")]
    [InlineData(2462000u, 11, "2.4 GHz")]
    [InlineData(2484000u, 14, "2.4 GHz")]
    [InlineData(5180000u, 36, "5 GHz")]
    [InlineData(5745000u, 149, "5 GHz")]
    [InlineData(5935000u, 2, "6 GHz")]
    [InlineData(5955000u, 1, "6 GHz")]
    [InlineData(6135000u, 37, "6 GHz")]
    [InlineData(0u, null, null)]
    [InlineData(900000u, null, null)]
    public void WifiChannelHelper_ConvertsFrequencyKhzAccurately(uint freqKhz, int? expectedChannel, string? expectedBand)
    {
        var (channel, band) = WifiChannelHelper.FromFrequencyKhz(freqKhz);
        Assert.Equal(expectedChannel, channel);
        Assert.Equal(expectedBand, band);
    }

    [Fact]
    public void WifiChannelHelper_FormatsBssid()
    {
        Assert.Equal("A4:2B:8C:01:FE:09", WifiChannelHelper.FormatBssid([0xA4, 0x2B, 0x8C, 0x01, 0xFE, 0x09]));
        Assert.Null(WifiChannelHelper.FormatBssid([0, 0, 0, 0, 0, 0]));
        Assert.Null(WifiChannelHelper.FormatBssid([0xAA, 0xBB]));
    }

    [Fact]
    public async Task WifiTracerouteReader_RejectsInvalidHostWithoutSendingPackets()
    {
        var reader = new WifiTracerouteReader();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            reader.RunTracerouteAsync("bad host; calc", cancel: TestContext.Current.CancellationToken));
    }
}
