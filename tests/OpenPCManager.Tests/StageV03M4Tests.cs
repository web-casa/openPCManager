using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class StageV03M4Tests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-rulepack-");
    private readonly ECDsa _signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _testKeyId = "test-rules-key";
    private readonly IReadOnlyDictionary<string, string> _trustedKeys;
    private readonly DateTimeOffset _now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    public StageV03M4Tests()
    {
        _trustedKeys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [_testKeyId] = _signingKey.ExportSubjectPublicKeyInfoPem(),
        };
    }

    public void Dispose()
    {
        _signingKey.Dispose();
        _root.Delete(recursive: true);
    }

    private RulePackPayload ValidPayload(
        int revision = RulePackPolicy.BuiltInRevision + 1,
        string? rulesVersion = null,
        DateTimeOffset? issuedAt = null,
        DateTimeOffset? expiresAt = null,
        IReadOnlyList<RulePackChoice>? choices = null,
        string? ini = null)
    {
        var iss = issuedAt ?? _now.AddMinutes(-5);
        var exp = expiresAt ?? _now.AddDays(30);
        return new RulePackPayload(
            RulePackPolicy.PayloadSchemaVersion,
            revision,
            rulesVersion ?? $"{revision}.0",
            iss,
            exp,
            MinAppVersion: "0.3.0",
            choices ?? [new("Sample App Cache", "app.sample.cache", Risk.Low, false)],
            ini ?? """
                [Sample App Cache]
                Section=Applications
                DetectFile=%LocalAppData%\SampleApp
                Default=False
                FileKey1=%LocalAppData%\SampleApp\Cache|*.*|RECURSE
                """);
    }

    private byte[] Sign(RulePackPayload payload, ECDsa? key = null, string? keyId = null) =>
        RulePackSigner.Sign(payload, key ?? _signingKey, keyId ?? _testKeyId);

    private RulePackVerificationResult Verify(
        byte[] envelope,
        int minExclusiveRevision = RulePackPolicy.BuiltInRevision,
        int? minInclusiveRevision = null,
        IReadOnlyDictionary<string, string>? trusted = null) =>
        RulePackVerifier.VerifyAndBuild(
            envelope,
            trusted ?? _trustedKeys,
            Winapp2Rules.TryReadStrict,
            RuleCatalog.CoreProtectedRuleIds,
            new FixedClock(_now),
            minExclusiveRevision,
            minInclusiveRevision);

    [Fact]
    public void DefaultPublicKeyPem_IsValidP256Spki()
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(RulePackPolicy.DefaultPublicKeyPem);
        Assert.Equal(256, ecdsa.KeySize);
        Assert.Contains(RulePackPolicy.DefaultKeyId, RulePackPolicy.DefaultTrustedKeys.Keys);
    }

    [Fact]
    public void ValidSignedPack_VerifiesMergesPreservesCoreAndScansTarget()
    {
        var envelope = Sign(ValidPayload());
        var result = Verify(envelope);

        Assert.Equal(RulePackStatus.Ok, result.Status);
        Assert.NotNull(result.Pack);
        var revNext = RulePackPolicy.BuiltInRevision + 1;
        Assert.Equal(revNext, result.Pack.Metadata.Revision);
        Assert.Equal($"{revNext}.0", result.Pack.Metadata.RulesVersion);
        Assert.Single(result.Pack.PackRules);

        var merged = RuleCatalog.MergeWithPack(result.Pack);
        Assert.Contains(merged, r => r.Id == "app.sample.cache");
        foreach (var coreRule in ScanRules.Default)
        {
            Assert.Contains(merged, r => r.Id == coreRule.Id && r.Equals(coreRule));
        }

        // Scan a synthetic temp directory using the newly verified rule.
        var local = Path.Combine(_root.FullName, "local");
        var cacheFile = Path.Combine(local, "SampleApp", "Cache", "chunk.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        File.WriteAllBytes(cacheFile, new byte[4096]);

        var scanner = new Scanner(
            new FileReader(),
            token => token.Equals("%LocalAppData%", StringComparison.OrdinalIgnoreCase) ? local : null,
            new FixedClock(_now));
        var snap = scanner.Scan(result.Pack.PackRules, "S-1-test", result.Pack.Metadata.RulesVersion, TestContext.Current.CancellationToken);
        var candidate = Assert.Single(snap.Candidates);
        Assert.Equal("app.sample.cache", candidate.Rule.Id);
        Assert.Equal(4096, candidate.Bytes);
    }

    [Fact]
    public void VerifyAndBuild_RejectsTamperedUntrustedExpiredFutureDowngradeAndOversized()
    {
        // Tampered payload
        var valid = Sign(ValidPayload());
        using (var doc = JsonDocument.Parse(valid))
        {
            var payloadBytes = Convert.FromBase64String(doc.RootElement.GetProperty("payloadBase64").GetString()!);
            payloadBytes[0] ^= 0x01;
            var tampered = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = 1,
                algorithm = RulePackPolicy.SignatureAlgorithm,
                keyId = _testKeyId,
                payloadBase64 = Convert.ToBase64String(payloadBytes),
                signatureBase64 = doc.RootElement.GetProperty("signatureBase64").GetString(),
            });
            Assert.Equal(RulePackStatus.InvalidSignature, Verify(tampered).Status);
        }

        // Tampered signature
        using (var doc = JsonDocument.Parse(valid))
        {
            var sigBytes = Convert.FromBase64String(doc.RootElement.GetProperty("signatureBase64").GetString()!);
            sigBytes[^1] ^= 0x80;
            var tampered = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = 1,
                algorithm = RulePackPolicy.SignatureAlgorithm,
                keyId = _testKeyId,
                payloadBase64 = doc.RootElement.GetProperty("payloadBase64").GetString(),
                signatureBase64 = Convert.ToBase64String(sigBytes),
            });
            Assert.Equal(RulePackStatus.InvalidSignature, Verify(tampered).Status);
        }

        // Untrusted key id
        Assert.Equal(RulePackStatus.UntrustedKey, Verify(Sign(ValidPayload(), keyId: "rogue-key")).Status);

        // Wrong signing key for trusted key id
        using (var wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            Assert.Equal(RulePackStatus.InvalidSignature, Verify(Sign(ValidPayload(), key: wrongKey)).Status);
        }

        // Expired
        Assert.Equal(RulePackStatus.Expired, Verify(Sign(ValidPayload(issuedAt: _now.AddDays(-10), expiresAt: _now.AddMinutes(-1)))).Status);

        // Future-dated
        Assert.Equal(RulePackStatus.FutureDated, Verify(Sign(ValidPayload(issuedAt: _now.AddHours(1), expiresAt: _now.AddDays(1)))).Status);

        // Downgrade below built-in revision and below active revision
        Assert.Equal(RulePackStatus.Downgrade, Verify(Sign(ValidPayload(revision: RulePackPolicy.BuiltInRevision))).Status);
        Assert.Equal(RulePackStatus.Downgrade, Verify(Sign(ValidPayload(revision: 6)), minInclusiveRevision: 7).Status);

        // Oversized envelope
        var oversized = new byte[RulePackPolicy.MaxEnvelopeBytes + 1];
        Assert.Equal(RulePackStatus.TooLarge, Verify(oversized).Status);
    }

    [Fact]
    public void VerifyAndBuild_RejectsCoreHijackProtectedRiskUnsupportedIniAndExtraSections()
    {
        // Attempt to hijack core rule id windows.temp
        var hijack = ValidPayload(choices: [new("Sample App Cache", "windows.temp", Risk.Low, false)]);
        Assert.Equal(RulePackStatus.UnsupportedContent, Verify(Sign(hijack)).Status);

        // Risk.Protected is disallowed in rule packs
        var protectedRisk = ValidPayload(choices: [new("Sample App Cache", "app.sample.cache", Risk.Protected, false)]);
        Assert.Equal(RulePackStatus.UnsupportedContent, Verify(Sign(protectedRisk)).Status);

        // Unsupported Winapp2 key (RegKey1) rejects the whole pack
        var regKeyIni = """
            [Sample App Cache]
            Section=Applications
            DetectFile=%LocalAppData%\SampleApp
            RegKey1=HKCU\Software\SampleApp|Token
            FileKey1=%LocalAppData%\SampleApp\Cache|*.*|RECURSE
            """;
        Assert.Equal(RulePackStatus.UnsupportedContent, Verify(Sign(ValidPayload(ini: regKeyIni))).Status);

        // Unsupported SpecialDetect key rejects the whole pack
        var specialDetectIni = """
            [Sample App Cache]
            Section=Applications
            SpecialDetect=DET_CHROME
            FileKey1=%LocalAppData%\SampleApp\Cache|*.*|RECURSE
            """;
        Assert.Equal(RulePackStatus.UnsupportedContent, Verify(Sign(ValidPayload(ini: specialDetectIni))).Status);

        // Unreferenced extra section rejects the whole pack (even without Detect=)
        var extraSectionIni = """
            [Sample App Cache]
            DetectFile=%LocalAppData%\SampleApp
            FileKey1=%LocalAppData%\SampleApp\Cache|*.*|RECURSE

            [Hidden Extra]
            FileKey1=%LocalAppData%\HiddenApp\Cache|*.*|RECURSE
            """;
        Assert.Equal(RulePackStatus.UnsupportedContent, Verify(Sign(ValidPayload(ini: extraSectionIni))).Status);
    }

    [Theory]
    [InlineData(@"%UserProfile%\Documents\MyApp")]
    [InlineData(@"%LocalAppData%\openPCManager\journal")]
    [InlineData(@"%UserProfile%\.ssh\keys")]
    [InlineData(@"%LocalAppData%\Microsoft\Edge\User Data\Default\Cookies")]
    [InlineData(@"%UserProfile%\Documents\WeChat Files\msg")]
    public void VerifyAndBuild_RejectsSensitiveTargetsEvenWithValidSignature(string dangerousRoot)
    {
        var ini = $"""
            [Bad Target]
            DetectFile=%LocalAppData%\BadTarget
            FileKey1={dangerousRoot}|*.*|RECURSE
            """;
        var payload = ValidPayload(
            choices: [new("Bad Target", "app.bad.target", Risk.Low, false)],
            ini: ini);
        Assert.Equal(RulePackStatus.UnsafeTarget, Verify(Sign(payload)).Status);
    }

    [Theory]
    [InlineData("http://raw.githubusercontent.com/web-casa/openPCManager/main/rules/rule-pack.opcm-rules.json", false)]
    [InlineData("file:///C:/temp/rules.json", false)]
    [InlineData("https://127.0.0.1/rules.json", false)]
    [InlineData("https://user:pass@example.com/rules.json", false)]
    [InlineData(RulePackPolicy.OfficialFeedUrl, true)]
    public void IsSafeFeedUri_EnforcesHttpsNonLoopbackNoUserInfo(string url, bool expected)
    {
        Assert.Equal(expected, RulePackPolicy.IsSafeFeedUri(new Uri(url)));
    }

    [Fact]
    public async Task RulePackStore_ImportReloadTamperFallbackOptInOnlineAndReset()
    {
        var ct = TestContext.Current.CancellationToken;
        var storePath = Path.Combine(_root.FullName, "rules", "active-pack.opcm-rules.json");
        var fetcher = new FakeRulePackFetcher();
        var store = new RulePackStore(storePath, _trustedKeys, new FixedClock(_now), fetcher);

        // Initially built-in.
        var initial = store.LoadActive();
        Assert.Null(initial.ActivePack);
        Assert.Equal(RulePackStatus.BuiltIn, initial.FallbackStatus);

        // Offline mode refuses online checks without calling fetcher.
        var (disabledStatus, _) = await store.CheckOnlineAsync(allowOnline: false, cancel: ct);
        Assert.Equal(RulePackStatus.NetworkDisabled, disabledStatus);
        Assert.Equal(0, fetcher.Calls);

        // Valid offline import persists and reloads cleanly in a new store instance.
        var revNext = RulePackPolicy.BuiltInRevision + 1;
        var revUpgrade = revNext + 1;
        var rev6 = Sign(ValidPayload(revision: revNext, rulesVersion: $"{revNext}.0"));
        var sourceFile = Path.Combine(_root.FullName, "import-v6.opcm-rules.json");
        File.WriteAllBytes(sourceFile, rev6);
        var (importStatus, afterImport) = store.ImportFile(sourceFile);
        Assert.Equal(RulePackStatus.Ok, importStatus);
        Assert.Equal(revNext, afterImport.ActivePack?.Revision);

        var reloaded = new RulePackStore(storePath, _trustedKeys, new FixedClock(_now)).LoadActive();
        Assert.Equal(RulePackStatus.Ok, reloaded.FallbackStatus);
        Assert.Equal(revNext, reloaded.ActivePack?.Revision);
        Assert.Contains(reloaded.Rules, r => r.Id == "app.sample.cache");

        // Opt-in online check with identical payload reports UpToDate.
        fetcher.Next = new(true, rev6);
        var (upToDateStatus, _) = await store.CheckOnlineAsync(allowOnline: true, cancel: ct);
        Assert.Equal(RulePackStatus.UpToDate, upToDateStatus);
        Assert.Equal(1, fetcher.Calls);

        // Tampered remote payload is rejected and leaves revNext active.
        var badRemote = (byte[])rev6.Clone();
        badRemote[badRemote.Length / 2] ^= 0x01;
        fetcher.Next = new(true, badRemote);
        var (badRemoteStatus, stillRev6) = await store.CheckOnlineAsync(allowOnline: true, cancel: ct);
        Assert.NotEqual(RulePackStatus.Ok, badRemoteStatus);
        Assert.Equal(revNext, stillRev6.ActivePack?.Revision);

        // Newer signed remote payload revUpgrade upgrades cleanly.
        var rev7 = Sign(ValidPayload(revision: revUpgrade, rulesVersion: $"{revUpgrade}.0"));
        fetcher.Next = new(true, rev7);
        var (upgradeStatus, afterUpgrade) = await store.CheckOnlineAsync(allowOnline: true, cancel: ct);
        Assert.Equal(RulePackStatus.Ok, upgradeStatus);
        Assert.Equal(revUpgrade, afterUpgrade.ActivePack?.Revision);

        // Tampering the stored pack on disk forces LoadActive() to fall back to built-in rules.
        var diskBytes = File.ReadAllBytes(storePath);
        diskBytes[^5] ^= 0x01;
        File.WriteAllBytes(storePath, diskBytes);
        var fallback = store.LoadActive();
        Assert.Null(fallback.ActivePack);
        Assert.Equal(RulePackStatus.InvalidFormat, fallback.FallbackStatus);

        // Reset deletes the stored pack and restores built-in rules.
        var reset = store.ResetToBuiltIn();
        Assert.Null(reset.ActivePack);
        Assert.False(File.Exists(storePath));
    }

    [Fact]
    public async Task MainViewModel_RulePackSettings_DefaultOfflineAndRespectBusyGuard()
    {
        var storePath = Path.Combine(_root.FullName, "vm-rules", "active-pack.opcm-rules.json");
        var revNext = RulePackPolicy.BuiltInRevision + 1;
        var fetcher = new FakeRulePackFetcher { Next = new(true, Sign(ValidPayload(revision: revNext, rulesVersion: $"{revNext}.0"))) };
        var store = new RulePackStore(storePath, _trustedKeys, new FixedClock(_now), fetcher);
        var active = store.LoadActive();
        var settings = new AppSettings();
        var scanSession = new ScanSession((_, _) => throw new InvalidOperationException());
        var vm = new MainViewModel(
            HealthSnapshot.Sample,
            settings,
            () => { },
            Page.Settings,
            new StubSecurityReader(),
            new StubSystemMeter(),
            scanSession,
            getActiveRules: () => active,
            pickRulePackFile: () => null,
            importRulePack: path =>
            {
                var res = store.ImportFile(path);
                if (res.Status == RulePackStatus.Ok) active = res.Active;
                return res;
            },
            checkRuleUpdatesAsync: async (allow, ct) =>
            {
                var res = await store.CheckOnlineAsync(allow, cancel: ct);
                if (res.Status == RulePackStatus.Ok) active = res.Active;
                return res;
            },
            resetRulePack: () =>
            {
                active = store.ResetToBuiltIn();
                return (RulePackStatus.BuiltIn, active);
            });

        // Default is strictly offline.
        Assert.False(settings.AllowOnlineRuleCheck);
        Assert.False(vm.AllowOnlineRuleCheck);
        Assert.False(vm.CheckRuleUpdatesCommand.CanExecute(null));
        Assert.False(vm.HasActiveRulePack);

        // Opt-in enables manual online check.
        vm.AllowOnlineRuleCheck = true;
        Assert.True(vm.CheckRuleUpdatesCommand.CanExecute(null));
        await vm.CheckRuleUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(1, fetcher.Calls);
        Assert.True(vm.HasActiveRulePack);
        Assert.Equal(revNext, active.ActivePack?.Revision);

        // Reset returns to built-in rules.
        vm.ResetRulePackCommand.Execute(null);
        Assert.False(vm.HasActiveRulePack);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeRulePackFetcher : IRulePackFetcher
    {
        public int Calls { get; private set; }
        public RulePackFetchResult Next { get; set; } = new(false, null, RulePackStatus.NetworkFailed);

        public Task<RulePackFetchResult> FetchAsync(Uri feedUri, CancellationToken cancel = default)
        {
            Calls++;
            return Task.FromResult(Next);
        }
    }

    private sealed class StubSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class StubSystemMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(null, 0, 1, 0, 1, 0, 0);
    }
}
