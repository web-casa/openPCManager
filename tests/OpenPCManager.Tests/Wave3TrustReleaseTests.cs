using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Updates;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave3TrustReleaseTests
{
    private const string SampleIni = """
        [Wave3 Test Cache]
        Section=Applications
        DetectFile=%LocalAppData%\Wave3SampleApp
        FileKey1=%LocalAppData%\Wave3SampleApp\Cache|*.*|RECURSE
        """;

    private static readonly DateTimeOffset FixedNow = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    private static RulePackPayload CreateSamplePayload(int revision, string rulesVersion = "7.0") =>
        new(
            RulePackPolicy.PayloadSchemaVersion,
            revision,
            rulesVersion,
            FixedNow.AddMinutes(-5),
            FixedNow.AddDays(30),
            "0.4.0",
            [new RulePackChoice("Wave3 Test Cache", "app.wave3.cache", Risk.Low, NeedsNetwork: false)],
            SampleIni);

    private static string ExportPublicPem(ECDsa key) => key.ExportSubjectPublicKeyInfoPem();

    private static RulePackVerificationResult VerifyWithKeys(
        byte[] envelopeBytes,
        IReadOnlyDictionary<string, string> trustedKeys,
        int minExclusiveRevision = RulePackPolicy.BuiltInRevision) =>
        RulePackVerifier.VerifyAndBuild(
            envelopeBytes,
            trustedKeys,
            Winapp2Rules.TryReadStrict,
            RuleCatalog.CoreProtectedRuleIds,
            new FixedTimeProvider(FixedNow),
            minExclusiveRevision);

    [Fact]
    public void RulePack_SignAndVerify_RoundTripsWithEphemeralP256Key()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string keyId = "ephemeral-v1";
        var payload = CreateSamplePayload(RulePackPolicy.BuiltInRevision + 1, "7.0");
        var envelopeBytes = RulePackSigner.Sign(payload, signingKey, keyId);

        var trusted = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [keyId] = ExportPublicPem(signingKey),
        };

        var result = VerifyWithKeys(envelopeBytes, trusted);
        Assert.Equal(RulePackStatus.Ok, result.Status);
        Assert.NotNull(result.Pack);
        Assert.Equal(keyId, result.Pack.Metadata.KeyId);
        Assert.Equal(RulePackPolicy.BuiltInRevision + 1, result.Pack.Metadata.Revision);
        Assert.Equal("app.wave3.cache", Assert.Single(result.Pack.PackRules).Id);
    }

    [Fact]
    public void RulePack_TamperedPayload_IsRejected()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string keyId = "ephemeral-v1";
        var payload = CreateSamplePayload(RulePackPolicy.BuiltInRevision + 1, "7.0");
        var envelopeBytes = RulePackSigner.Sign(payload, signingKey, keyId);

        var envelope = JsonSerializer.Deserialize<RulePackEnvelope>(
            envelopeBytes,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var originalPayloadBytes = Convert.FromBase64String(envelope.PayloadBase64);
        var tamperedJson = Encoding.UTF8.GetString(originalPayloadBytes).Replace("7.0", "9.9", StringComparison.Ordinal);
        var tamperedEnvelope = envelope with
        {
            PayloadBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(tamperedJson)),
        };
        var tamperedBytes = JsonSerializer.SerializeToUtf8Bytes(
            tamperedEnvelope,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var trusted = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [keyId] = ExportPublicPem(signingKey),
        };

        var result = VerifyWithKeys(tamperedBytes, trusted);
        Assert.Equal(RulePackStatus.InvalidSignature, result.Status);
        Assert.Null(result.Pack);
    }

    [Fact]
    public void RulePack_WrongKeyAndUnknownKeyId_AreRejected()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string keyId = "ephemeral-v1";
        var envelopeBytes = RulePackSigner.Sign(CreateSamplePayload(RulePackPolicy.BuiltInRevision + 1), signingKey, keyId);

        var wrongTrusted = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [keyId] = ExportPublicPem(wrongKey),
        };
        Assert.Equal(RulePackStatus.InvalidSignature, VerifyWithKeys(envelopeBytes, wrongTrusted).Status);

        var unknownIdTrusted = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["other-key-id"] = ExportPublicPem(signingKey),
        };
        Assert.Equal(RulePackStatus.UntrustedKey, VerifyWithKeys(envelopeBytes, unknownIdTrusted).Status);
    }

    [Fact]
    public void RulePack_KeyRotation_SupportsOverlapThenRevocation()
    {
        using var oldKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var newKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string oldKeyId = "prod-v1";
        const string newKeyId = "prod-v2";

        var oldPack = RulePackSigner.Sign(CreateSamplePayload(RulePackPolicy.BuiltInRevision + 1, "7.0"), oldKey, oldKeyId);
        var newPack = RulePackSigner.Sign(CreateSamplePayload(RulePackPolicy.BuiltInRevision + 2, "8.0"), newKey, newKeyId);

        // Transition phase: both keys are trusted.
        var overlapKeys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [oldKeyId] = ExportPublicPem(oldKey),
            [newKeyId] = ExportPublicPem(newKey),
        };
        var oldOverlapResult = VerifyWithKeys(oldPack, overlapKeys);
        var newOverlapResult = VerifyWithKeys(newPack, overlapKeys);
        Assert.Equal(RulePackStatus.Ok, oldOverlapResult.Status);
        Assert.Equal(oldKeyId, oldOverlapResult.Pack!.Metadata.KeyId);
        Assert.Equal(RulePackStatus.Ok, newOverlapResult.Status);
        Assert.Equal(newKeyId, newOverlapResult.Pack!.Metadata.KeyId);

        // Post-rotation revocation: old key removed, only new key remains trusted.
        var rotatedOnlyKeys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [newKeyId] = ExportPublicPem(newKey),
        };
        Assert.Equal(RulePackStatus.UntrustedKey, VerifyWithKeys(oldPack, rotatedOnlyKeys).Status);
        Assert.Equal(RulePackStatus.Ok, VerifyWithKeys(newPack, rotatedOnlyKeys).Status);
    }

    [Theory]
    [InlineData("v0.7.0", 0, 7, 0, null)]
    [InlineData("V1.2.3", 1, 2, 3, null)]
    [InlineData("0.7.0-beta.1", 0, 7, 0, "beta.1")]
    [InlineData("v2.0.0-alpha.1+build.42", 2, 0, 0, "alpha.1")]
    public void SemVerComparer_TryParse_ValidVersions(string input, int major, int minor, int patch, string? preRelease)
    {
        Assert.True(SemVerComparer.TryParse(input, out var parsed));
        Assert.Equal(major, parsed.Major);
        Assert.Equal(minor, parsed.Minor);
        Assert.Equal(patch, parsed.Patch);
        Assert.Equal(preRelease, parsed.PreRelease);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v")]
    [InlineData("0.7")]
    [InlineData("0.7.0.1")]
    [InlineData("vv0.7.0")]
    [InlineData("01.2.3")]
    [InlineData("0.02.3")]
    [InlineData("0.7.0-")]
    [InlineData("0.7.0+")]
    [InlineData("0.7.0-01")]
    [InlineData("0.7.0-alpha..1")]
    [InlineData("0.7.0 beta")]
    [InlineData("not-a-version")]
    public void SemVerComparer_TryParse_RejectsMalformedVersions(string? input)
    {
        Assert.False(SemVerComparer.TryParse(input, out _));
        Assert.False(SemVerComparer.IsNewer(input, "0.6.0"));
    }

    [Theory]
    [InlineData("v0.7.0", "0.7.0-beta.1", 1)]
    [InlineData("0.7.0-beta.10", "0.7.0-beta.2", 1)]
    [InlineData("0.7.0-alpha", "0.7.0-beta", -1)]
    [InlineData("0.7.0-1", "0.7.0-alpha", -1)]
    [InlineData("0.7.0-alpha", "0.7.0-alpha.1", -1)]
    [InlineData("v0.7.0+build.1", "0.7.0+build.2", 0)]
    [InlineData("0.8.0", "v0.7.9", 1)]
    [InlineData("0.6.9", "0.7.0", -1)]
    public void SemVerComparer_Compare_FollowsPrecedenceRules(string left, string right, int expectedSign)
    {
        Assert.True(SemVerComparer.TryCompare(left, right, out var comparison));
        Assert.Equal(expectedSign, Math.Sign(comparison));
        Assert.Equal(expectedSign > 0, SemVerComparer.IsNewer(left, right));
    }

    [Fact]
    public async Task AppUpdateChecker_OfflineDefault_NeverCallsHandler()
    {
        var handler = new StubHttpMessageHandler(_ => throw new InvalidOperationException("Network must not be called."));
        using var checker = new AppUpdateChecker("0.6.0", handler, disposeHandler: true);

        var result = await checker.CheckForUpdatesAsync(cancel: TestContext.Current.CancellationToken);

        Assert.Equal(AppUpdateCheckStatus.DisabledOffline, result.Status);
        Assert.Equal(0, handler.CallCount);
        Assert.Equal("0.6.0", result.CurrentVersion);
        Assert.Null(result.LatestVersion);
        Assert.Empty(result.Assets);
    }

    [Fact]
    public async Task AppUpdateChecker_UpToDate_WhenRemoteEqualsOrIsOlderThanCurrent()
    {
        const string json = """
            {
              "tag_name": "v0.7.0",
              "html_url": "https://github.com/web-casa/openPCManager/releases/tag/v0.7.0",
              "body": "Maintenance release.",
              "assets": []
            }
            """;

        var handler = new StubHttpMessageHandler(req =>
        {
            Assert.Equal(AppUpdatePolicy.OfficialReleasesApiUrl, req.RequestUri!.AbsoluteUri);
            Assert.Contains(req.Headers.UserAgent, p => p.Product?.Name == "openPCManager" && p.Product.Version == "0.7.0");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });

        using var checker = new AppUpdateChecker("0.7.0", handler, disposeHandler: true);
        var result = await checker.CheckForUpdatesAsync(allowOnlineCheck: true, cancel: TestContext.Current.CancellationToken);

        Assert.Equal(AppUpdateCheckStatus.UpToDate, result.Status);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal("0.7.0", result.LatestVersion);
        Assert.Equal("https://github.com/web-casa/openPCManager/releases/tag/v0.7.0", result.ReleasePageUrl);
    }

    [Fact]
    public async Task AppUpdateChecker_UpdateAvailable_ParsesAssetDigestsFromFieldAndBody()
    {
        var fieldHash = new string('a', 64);
        var bodyHash = new string('B', 64);
        var json = $$"""
            {
              "tag_name": "v0.7.0",
              "html_url": "https://github.com/web-casa/openPCManager/releases/tag/v0.7.0",
              "body": "Release notes for v0.7.0\n\nSHA256SUMS.txt:\n{{bodyHash}}  openPCManager-0.7.0-win-arm64.zip",
              "assets": [
                {
                  "name": "openPCManager-0.7.0-win-x64.zip",
                  "size": 12345678,
                  "digest": "sha256:{{fieldHash}}",
                  "browser_download_url": "https://github.com/web-casa/openPCManager/releases/download/v0.7.0/openPCManager-0.7.0-win-x64.zip"
                },
                {
                  "name": "openPCManager-0.7.0-win-arm64.zip",
                  "size": 9876543
                }
              ]
            }
            """;

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });

        using var checker = new AppUpdateChecker("0.6.0", handler, disposeHandler: true);
        var result = await checker.CheckForUpdatesAsync(allowOnlineCheck: true, cancel: TestContext.Current.CancellationToken);

        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal("0.7.0", result.LatestVersion);
        Assert.Equal("https://github.com/web-casa/openPCManager/releases/tag/v0.7.0", result.ReleasePageUrl);
        Assert.Contains("Release notes for v0.7.0", result.ReleaseNotesSummary);
        Assert.Equal(2, result.Assets.Count);
        Assert.Equal("openPCManager-0.7.0-win-x64.zip", result.Assets[0].Name);
        Assert.Equal(12345678L, result.Assets[0].SizeBytes);
        Assert.Equal(fieldHash, result.Assets[0].Sha256Digest);
        Assert.Equal("openPCManager-0.7.0-win-arm64.zip", result.Assets[1].Name);
        Assert.Equal(9876543L, result.Assets[1].SizeBytes);
        Assert.Equal(bodyHash.ToLowerInvariant(), result.Assets[1].Sha256Digest);
    }

    [Fact]
    public async Task AppUpdateChecker_OversizedResponse_IsRejected()
    {
        var oversizedBytes = new byte[AppUpdatePolicy.MaxResponseBytes + 1];
        Array.Fill(oversizedBytes, (byte)' ');
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(oversizedBytes),
        });

        using var checker = new AppUpdateChecker("0.6.0", handler, disposeHandler: true);
        var result = await checker.CheckForUpdatesAsync(allowOnlineCheck: true, cancel: TestContext.Current.CancellationToken);

        Assert.Equal(AppUpdateCheckStatus.Failed, result.Status);
        Assert.Contains("size limit", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AppUpdateChecker_OversizedStreamingResponseWithoutContentLength_IsRejected()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new UnknownLengthContent(AppUpdatePolicy.MaxResponseBytes + 1024),
        });

        using var checker = new AppUpdateChecker("0.6.0", handler, disposeHandler: true);
        var result = await checker.CheckForUpdatesAsync(allowOnlineCheck: true, cancel: TestContext.Current.CancellationToken);

        Assert.Equal(AppUpdateCheckStatus.Failed, result.Status);
        Assert.Contains("size limit", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("http://github.com/web-casa/openPCManager/releases/tag/v0.7.0")]
    [InlineData("https://evil.example/web-casa/openPCManager/releases/tag/v0.7.0")]
    [InlineData("https://github.com/other-org/other-repo/releases/tag/v0.7.0")]
    [InlineData("https://user:pass@github.com/web-casa/openPCManager/releases/tag/v0.7.0")]
    [InlineData("https://github.com:8443/web-casa/openPCManager/releases/tag/v0.7.0")]
    [InlineData("https://github.com/web-casa/openPCManager/releases/../../other")]
    public async Task AppUpdateChecker_UnsafeReleasePageUrl_IsSanitizedToNull(string unsafeUrl)
    {
        Assert.False(AppUpdatePolicy.IsSafeReleasePageUrl(unsafeUrl));

        var json = JsonSerializer.Serialize(new
        {
            tag_name = "v0.7.0",
            html_url = unsafeUrl,
            body = "Test release",
            assets = Array.Empty<object>(),
        });
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });

        using var checker = new AppUpdateChecker("0.6.0", handler, disposeHandler: true);
        var result = await checker.CheckForUpdatesAsync(allowOnlineCheck: true, cancel: TestContext.Current.CancellationToken);

        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Null(result.ReleasePageUrl);
    }

    [Fact]
    public async Task AppUpdateChecker_PreCancelledToken_ReturnsCancelledWithoutNetworkCall()
    {
        var handler = new StubHttpMessageHandler(_ => throw new InvalidOperationException("Must not call handler."));
        using var checker = new AppUpdateChecker("0.6.0", handler, disposeHandler: true);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await checker.CheckForUpdatesAsync(allowOnlineCheck: true, cancel: cts.Token);

        Assert.Equal(AppUpdateCheckStatus.Cancelled, result.Status);
        Assert.Equal(0, handler.CallCount);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(responder(request));
        }
    }

    private sealed class UnknownLengthContent(int totalBytes) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var chunk = new byte[16 * 1024];
            Array.Fill(chunk, (byte)' ');
            var remaining = totalBytes;
            while (remaining > 0)
            {
                var toWrite = Math.Min(remaining, chunk.Length);
                await stream.WriteAsync(chunk.AsMemory(0, toWrite)).ConfigureAwait(false);
                remaining -= toWrite;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
