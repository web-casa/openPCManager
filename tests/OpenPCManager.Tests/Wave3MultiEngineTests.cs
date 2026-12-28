using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave3MultiEngineTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-wave3-wav-");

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
    // 1. Default Mode & Catalog
    // -------------------------------------------------------------------------

    [Fact]
    public void ExternalEngineCatalog_DefaultsToDefenderOnly_AndUsesHttpsOfficialUrls()
    {
        Assert.Equal(MultiEngineScanMode.DefenderOnly, ExternalEngineCatalog.DefaultMode);
        Assert.Equal(0, (int)MultiEngineScanMode.DefenderOnly);

        Assert.True(ExternalEngineCatalog.LokiRs.IsRecommendedSecondary);
        Assert.Equal("GPL-3.0", ExternalEngineCatalog.LokiRs.License);
        Assert.Contains(EngineInstallMethod.ReleaseArchiveImport, ExternalEngineCatalog.LokiRs.SupportedInstallMethods);

        Assert.Equal("Cisco.ClamAV", ExternalEngineCatalog.ClamAv.WinGetPackageId);
        Assert.True(ExternalEngineCatalog.ClamAv.IsOutOfProcessCliOnly);
        Assert.Contains(EngineInstallMethod.WinGet, ExternalEngineCatalog.ClamAv.SupportedInstallMethods);
        Assert.Contains(EngineInstallMethod.ReleaseArchiveImport, ExternalEngineCatalog.ClamAv.SupportedInstallMethods);

        Assert.Equal(
            "scoop bucket add sylvode https://github.com/sylvode/scoop-bucket && scoop install sd",
            ExternalEngineCatalog.SylvodeSd.ScoopInstallCommand);
        Assert.Contains(EngineInstallMethod.ScoopCommand, ExternalEngineCatalog.SylvodeSd.SupportedInstallMethods);

        Assert.Contains(EngineInstallMethod.BuiltIn, ExternalEngineCatalog.PeHeuristic.SupportedInstallMethods);
        Assert.False(ExternalEngineCatalog.PeHeuristic.IsOutOfProcessCliOnly);

        foreach (var descriptor in ExternalEngineCatalog.All)
        {
            if (descriptor.OfficialDownloadUrl is not null)
            {
                Assert.True(Uri.TryCreate(descriptor.OfficialDownloadUrl, UriKind.Absolute, out var uri));
                Assert.Equal(Uri.UriSchemeHttps, uri.Scheme);
            }
        }
    }

    // -------------------------------------------------------------------------
    // 2. Output Parsers & Read-Only Argument Checks
    // -------------------------------------------------------------------------

    [Fact]
    public void LokiRsEngineAdapter_ParsesJsonlAndIgnoresNoise()
    {
        const string output = """
            not-json banner line
            {"level":"INFO","message":"Starting Loki-RS scan"}
            {"level":"ALERT","file":"C:\\Samples\\bad.exe","rule":"MAL_Backdoor_Test","message":"Matched YARA-Forge rule","score":95,"reasons":["yara:MAL_Backdoor_Test","entropy>7.4"]}
            {"level":"WARNING","file":"C:\\Samples\\sus.dll","message":"Suspicious import","score":65}
            {"level":"NOTICE","file":"C:\\Samples\\info.bin","message":"Notice hit","score":40}
            {broken json
            """;

        var findings = LokiRsEngineAdapter.ParseLokiOutput(output);
        Assert.Equal(3, findings.Count);

        Assert.Equal(ScanEngineKind.LokiRs, findings[0].Engine);
        Assert.Equal(EngineFindingSeverity.Critical, findings[0].Severity);
        Assert.Equal(@"C:\Samples\bad.exe", findings[0].TargetPath);
        Assert.Equal("MAL_Backdoor_Test", findings[0].RuleOrSignature);
        Assert.Equal("Matched YARA-Forge rule", findings[0].Message);
        Assert.Equal(95, findings[0].Score);
        Assert.NotNull(findings[0].Reasons);
        Assert.Equal(2, findings[0].Reasons!.Count);

        Assert.Equal(EngineFindingSeverity.High, findings[1].Severity);
        Assert.Equal(65, findings[1].Score);
        Assert.Equal(EngineFindingSeverity.Medium, findings[2].Severity);

        var args = LokiRsEngineAdapter.BuildArguments(@"C:\ScanTarget");
        Assert.Contains("--jsonl", args);
        Assert.Contains(@"C:\ScanTarget", args);
    }

    [Fact]
    public void ClamAvEngineAdapter_NeverPassesMutatingFlags_AndParsesFoundLines()
    {
        var fileArgs = ClamAvEngineAdapter.BuildArguments(@"C:\Temp\sample.exe", recursive: false);
        Assert.Contains("--no-summary", fileArgs);
        Assert.Contains("--stdout", fileArgs);
        Assert.DoesNotContain("--remove", fileArgs, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("--move", fileArgs, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("--copy", fileArgs, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("-r", fileArgs, StringComparer.OrdinalIgnoreCase);

        var dirArgs = ClamAvEngineAdapter.BuildArguments(@"C:\Temp\dir", recursive: true);
        Assert.Contains("-r", dirArgs);
        Assert.DoesNotContain("--remove", dirArgs, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("--move", dirArgs, StringComparer.OrdinalIgnoreCase);

        const string output = """
            C:\Temp\clean.txt: OK
            C:\Temp\empty.bin: Empty file
            C:\Temp\eicar.com: Win.Test.EICAR_HDB-1 FOUND
            C:\Temp\sub dir\trojan.exe: Win.Trojan.Sample-123 FOUND
            """;

        var findings = ClamAvEngineAdapter.ParseClamAvOutput(output);
        Assert.Equal(2, findings.Count);
        Assert.Equal(@"C:\Temp\eicar.com", findings[0].TargetPath);
        Assert.Equal("Win.Test.EICAR_HDB-1", findings[0].RuleOrSignature);
        Assert.Equal(@"C:\Temp\sub dir\trojan.exe", findings[1].TargetPath);
        Assert.Equal("Win.Trojan.Sample-123", findings[1].RuleOrSignature);
        Assert.All(findings, f => Assert.Equal(ScanEngineKind.ClamAv, f.Engine));
    }

    [Fact]
    public void YaraXEngineAdapter_BuildsReadOnlyArgs_AndParsesMatches()
    {
        var args = YaraXEngineAdapter.BuildArguments(@"C:\Rules\core.yar", @"C:\Targets\bin");
        Assert.Equal(["scan", @"C:\Rules\core.yar", @"C:\Targets\bin"], args);

        const string output = """
            warning[slow_pattern]: slow regex
            error[E001]: skipped rule
            note: ignored line
            default.Suspicious_Loader C:\Targets\bin\loader.exe
            Custom_Rule C:\Targets\bin\has spaces\drop.dll
            """;

        var findings = YaraXEngineAdapter.ParseYaraXOutput(output);
        Assert.Equal(2, findings.Count);
        Assert.Equal("default.Suspicious_Loader", findings[0].RuleOrSignature);
        Assert.Equal(@"C:\Targets\bin\loader.exe", findings[0].TargetPath);
        Assert.Equal("Custom_Rule", findings[1].RuleOrSignature);
        Assert.Equal(@"C:\Targets\bin\has spaces\drop.dll", findings[1].TargetPath);
    }

    [Fact]
    public void SylvodeSdEngineAdapter_NeverPassesMutatingFlags_AndParsesJsonAndText()
    {
        var args = SylvodeSdEngineAdapter.BuildArguments(@"C:\Temp\sample");
        Assert.Contains("scan", args);
        Assert.DoesNotContain("--quarantine", args, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("--delete", args, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("--remove", args, StringComparer.OrdinalIgnoreCase);

        const string jsonOutput = """
            [
              {"severity":"critical","path":"C:\\a.exe","rule":"Ransom_Test","message":"Ransomware indicator","score":90},
              {"severity":"medium","path":"C:\\b.dll","name":"Packer_Hint"}
            ]
            """;
        var jsonFindings = SylvodeSdEngineAdapter.ParseSylvodeSdOutput(jsonOutput);
        Assert.Equal(2, jsonFindings.Count);
        Assert.Equal(EngineFindingSeverity.Critical, jsonFindings[0].Severity);
        Assert.Equal("Ransom_Test", jsonFindings[0].RuleOrSignature);
        Assert.Equal(EngineFindingSeverity.Medium, jsonFindings[1].Severity);

        const string textOutput = "[HIGH] C:\\c.exe - Suspicious behavior\nFOUND: C:\\d.exe";
        var textFindings = SylvodeSdEngineAdapter.ParseSylvodeSdOutput(textOutput);
        Assert.Equal(2, textFindings.Count);
        Assert.Equal(@"C:\c.exe", textFindings[0].TargetPath);
        Assert.Equal(@"C:\d.exe", textFindings[1].TargetPath);
    }

    // -------------------------------------------------------------------------
    // 3. PE Heuristic Scorer & Adapter
    // -------------------------------------------------------------------------

    [Fact]
    public void PeHeuristicScorer_ComputesShannonEntropyAndAdvisoryRiskScores()
    {
        var zeros = new byte[4096];
        Assert.Equal(0.0, PeHeuristicScorer.CalculateShannonEntropy(zeros), precision: 4);

        var uniform = new byte[256 * 16];
        for (var i = 0; i < uniform.Length; i++)
        {
            uniform[i] = (byte)(i % 256);
        }

        Assert.InRange(PeHeuristicScorer.CalculateShannonEntropy(uniform), 7.99, 8.01);

        var scorer = new PeHeuristicScorer();

        // Clean signed binary -> Low / score 0
        var cleanResult = scorer.Score(new PeFeatureInput(
            MaxSectionEntropy: 5.8,
            OverallEntropy: 5.2,
            SectionNames: [".text", ".rdata", ".data", ".rsrc"],
            ImportedApis: ["CreateFileW", "ReadFile", "CloseHandle"],
            IsSigned: true,
            IsSignatureTrusted: true));
        Assert.Equal(0, cleanResult.Score);
        Assert.Equal("Low", cleanResult.Level);
        Assert.Empty(cleanResult.ReasonKeys);
        Assert.True(cleanResult.IsAdvisoryOnly);

        // Suspicious packed + injection + untrusted -> Critical, clamped <= 100
        var riskyResult = scorer.Score(new PeFeatureInput(
            MaxSectionEntropy: 7.8,
            OverallEntropy: 7.5,
            SectionNames: ["UPX0", "UPX1", ".themida"],
            ImportedApis: ["VirtualAllocEx", "WriteProcessMemory", "CreateRemoteThread", "GetAsyncKeyState", "SetWindowsHookExW"],
            IsSigned: true,
            IsSignatureTrusted: false));
        Assert.Equal(100, riskyResult.Score);
        Assert.Equal("Critical", riskyResult.Level);
        Assert.True(riskyResult.IsAdvisoryOnly);
        Assert.Contains("entropy.very_high", riskyResult.ReasonKeys);
        Assert.Contains("api.process_injection_triad", riskyResult.ReasonKeys);
        Assert.Contains("api.keylogging_hook_pair", riskyResult.ReasonKeys);
        Assert.Contains("signature.untrusted", riskyResult.ReasonKeys);
        Assert.Contains("section.upx0", riskyResult.ReasonKeys);
    }

    [Fact]
    public async Task PeHeuristicEngineAdapter_HandlesNonPeAndRealAssemblySafely()
    {
        var ct = TestContext.Current.CancellationToken;
        var adapter = new PeHeuristicEngineAdapter(
            signatureVerifier: _ => AuthenticodeStatus.ValidMicrosoft,
            reportScoreThreshold: 0);

        Assert.True(adapter.CheckAvailability().IsAvailable);

        var txtFile = Path.Combine(_tempDir.FullName, "plain.txt");
        await File.WriteAllTextAsync(txtFile, "hello world", ct);
        var txtReport = await adapter.ScanAsync(txtFile, ct);
        Assert.Equal(EngineRunStatus.Completed, txtReport.Status);
        Assert.Empty(txtReport.Findings);

        var selfDll = typeof(Wave3MultiEngineTests).Assembly.Location;
        Assert.True(File.Exists(selfDll));
        var peReport = await adapter.ScanAsync(selfDll, ct);
        Assert.Equal(EngineRunStatus.Completed, peReport.Status);
        Assert.Single(peReport.Findings);
        Assert.True(peReport.Findings[0].IsAdvisoryOnly);
    }

    // -------------------------------------------------------------------------
    // 4. Orchestrator
    // -------------------------------------------------------------------------

    [Fact]
    public async Task MultiEngineOrchestrator_HonorsDefenderOnlyDefault_AndIsolatesFailures()
    {
        var ct = TestContext.Current.CancellationToken;
        var defender = new FakeAdapter(ScanEngineKind.Defender, available: true, findings:
        [
            new EngineScanFinding(ScanEngineKind.Defender, EngineFindingSeverity.High, @"C:\x.exe", "DefRule", "Hit"),
        ]);
        var loki = new FakeAdapter(ScanEngineKind.LokiRs, available: true, findings:
        [
            new EngineScanFinding(ScanEngineKind.LokiRs, EngineFindingSeverity.Critical, @"C:\x.exe", "LokiRule", "Hit"),
            new EngineScanFinding(ScanEngineKind.LokiRs, EngineFindingSeverity.Critical, @"C:\x.exe", "LokiRule", "Duplicate hit"),
        ]);
        var throwing = new FakeAdapter(ScanEngineKind.ClamAv, available: true, throwOnScan: true);
        var unavailable = new FakeAdapter(ScanEngineKind.YaraX, available: false);

        var orchestrator = new MultiEngineScanOrchestrator([defender, loki, throwing, unavailable]);
        Assert.Equal(MultiEngineScanMode.DefenderOnly, orchestrator.DefaultMode);

        // Even if caller passes LokiRs while mode is DefenderOnly, secondary engines must NOT execute.
        var defaultReport = await orchestrator.ScanAsync(
            @"C:\x.exe",
            mode: MultiEngineScanMode.DefenderOnly,
            selectedEngines: [ScanEngineKind.Defender, ScanEngineKind.LokiRs, ScanEngineKind.ClamAv],
            cancel: ct);
        Assert.Equal(MultiEngineScanMode.DefenderOnly, defaultReport.Mode);
        Assert.Equal(1, defender.ScanCalls);
        Assert.Equal(0, loki.ScanCalls);
        Assert.Equal(0, throwing.ScanCalls);
        Assert.Single(defaultReport.Findings);

        // Explicit MultiEngine mode runs selected engines, isolates failures, and deduplicates findings.
        var multiReport = await orchestrator.ScanAsync(
            @"C:\x.exe",
            mode: MultiEngineScanMode.MultiEngine,
            selectedEngines: [ScanEngineKind.Defender, ScanEngineKind.LokiRs, ScanEngineKind.ClamAv, ScanEngineKind.YaraX],
            cancel: ct);
        Assert.Equal(2, defender.ScanCalls);
        Assert.Equal(1, loki.ScanCalls);
        Assert.Equal(1, throwing.ScanCalls);
        Assert.Equal(0, unavailable.ScanCalls);
        Assert.True(multiReport.AnyEngineFailed);
        Assert.True(multiReport.HasHighOrCritical);
        Assert.Equal(2, multiReport.Findings.Count); // Loki duplicate removed
        Assert.Contains(multiReport.EngineReports, r => r.Engine == ScanEngineKind.ClamAv && r.Status == EngineRunStatus.Failed);
        Assert.Contains(multiReport.EngineReports, r => r.Engine == ScanEngineKind.YaraX && r.Status == EngineRunStatus.Unavailable);
    }

    // -------------------------------------------------------------------------
    // 5. Engine Setup Manager (Zip-Slip, Symlink, Caps, Import, WinGet Args)
    // -------------------------------------------------------------------------

    [Fact]
    public void EngineSetupManager_RejectsZipSlip_AndCleansUpStaging()
    {
        var baseDir = Path.Combine(_tempDir.FullName, "engines-zipslip");
        var zipPath = Path.Combine(_tempDir.FullName, "evil.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../escaped.exe");
            using var s = entry.Open();
            s.Write(Encoding.ASCII.GetBytes("MZ"));
        }

        var manager = new EngineSetupManager(baseDir);
        var result = manager.ImportEngineArchiveOrBinary(ScanEngineKind.LokiRs, zipPath);
        Assert.False(result.Succeeded);
        Assert.Contains("Zip-Slip", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_tempDir.FullName, "escaped.exe")));
        Assert.False(Directory.Exists(Path.Combine(baseDir, "loki-rs")));
    }

    [Fact]
    public void EngineSetupManager_RejectsSymlinkZipEntries()
    {
        var baseDir = Path.Combine(_tempDir.FullName, "engines-symlink");
        var zipPath = Path.Combine(_tempDir.FullName, "symlink.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("loki-rs.exe");
            // Unix S_IFLNK (0xA000) in upper 16 bits.
            entry.ExternalAttributes = unchecked((int)(0xA1FFu << 16));
            using var s = entry.Open();
            s.Write(Encoding.ASCII.GetBytes("/etc/passwd"));
        }

        var manager = new EngineSetupManager(baseDir);
        var result = manager.ImportEngineArchiveOrBinary(ScanEngineKind.LokiRs, zipPath);
        Assert.False(result.Succeeded);
        Assert.Contains("symlink", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EngineSetupManager_EnforcesFileCountCap()
    {
        var baseDir = Path.Combine(_tempDir.FullName, "engines-countcap");
        var zipPath = Path.Combine(_tempDir.FullName, "too-many.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            for (var i = 0; i < EngineSetupManager.MaxExtractedFiles + 1; i++)
            {
                var entry = zip.CreateEntry($"file_{i}.txt");
                using var s = entry.Open();
                s.WriteByte((byte)'x');
            }
        }

        var manager = new EngineSetupManager(baseDir);
        var result = manager.ImportEngineArchiveOrBinary(ScanEngineKind.LokiRs, zipPath);
        Assert.False(result.Succeeded);
        Assert.Contains("count", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EngineSetupManager_EnforcesTotalUncompressedByteCap()
    {
        var baseDir = Path.Combine(_tempDir.FullName, "engines-sizecap");
        var zipPath = Path.Combine(_tempDir.FullName, "too-large.zip");

        // Create a highly compressible sparse payload slightly exceeding 250 MB uncompressed.
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("loki-rs.exe", CompressionLevel.Fastest);
            using var s = entry.Open();
            var chunk = new byte[1024 * 1024]; // 1 MB of zeros compresses to ~1 KB
            for (var i = 0; i < 251; i++)
            {
                s.Write(chunk);
            }
        }

        var manager = new EngineSetupManager(baseDir);
        var result = manager.ImportEngineArchiveOrBinary(ScanEngineKind.LokiRs, zipPath);
        Assert.False(result.Succeeded);
        Assert.Contains("size", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EngineSetupManager_ImportsValidArchiveAndSingleExe_AndBuildsSafeWinGetArgs()
    {
        var baseDir = Path.Combine(_tempDir.FullName, "engines-valid");
        var zipPath = Path.Combine(_tempDir.FullName, "loki-rs-win64.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var exe = zip.CreateEntry("loki-rs-v2/loki-rs.exe");
            using (var s = exe.Open())
            {
                s.Write(Encoding.ASCII.GetBytes("MZ-stub-loki"));
            }

            var readme = zip.CreateEntry("loki-rs-v2/README.md");
            using (var s = readme.Open())
            {
                s.Write(Encoding.UTF8.GetBytes("Loki-RS"));
            }
        }

        var manager = new EngineSetupManager(baseDir);
        var zipResult = manager.ImportEngineArchiveOrBinary(ScanEngineKind.LokiRs, zipPath);
        Assert.True(zipResult.Succeeded, zipResult.Error);
        Assert.Equal(2, zipResult.FilesExtracted);
        Assert.NotNull(zipResult.ExecutablePath);
        Assert.True(File.Exists(zipResult.ExecutablePath));

        var detected = manager.Detect(ScanEngineKind.LokiRs);
        Assert.True(detected.IsAvailable);
        Assert.Equal(zipResult.ExecutablePath, detected.ExecutablePath);

        // Single .exe import.
        var exeSource = Path.Combine(_tempDir.FullName, "sd.exe");
        File.WriteAllText(exeSource, "MZ-stub-sd");
        var exeResult = manager.ImportEngineArchiveOrBinary(ScanEngineKind.SylvodeSd, exeSource);
        Assert.True(exeResult.Succeeded, exeResult.Error);
        Assert.Equal(1, exeResult.FilesExtracted);
        Assert.True(File.Exists(exeResult.ExecutablePath));

        // WinGet args validate Cisco.ClamAV and do NOT silently accept agreements by default.
        var defaultArgs = manager.BuildClamAvWinGetInstallArgs();
        Assert.Contains("Cisco.ClamAV", defaultArgs);
        Assert.Contains("--exact", defaultArgs);
        Assert.DoesNotContain("--accept-package-agreements", defaultArgs);
        Assert.DoesNotContain("--accept-source-agreements", defaultArgs);

        var explicitArgs = manager.BuildClamAvWinGetInstallArgs(acceptPackageAgreements: true, acceptSourceAgreements: true);
        Assert.Contains("--accept-package-agreements", explicitArgs);
        Assert.Contains("--accept-source-agreements", explicitArgs);

        Assert.Equal(ExternalEngineCatalog.LokiRsDownloadUrl, manager.GetOfficialDownloadUrl(ScanEngineKind.LokiRs));
        Assert.Equal(ExternalEngineCatalog.SylvodeSdScoopCommand, manager.GetScoopInstallCommand(ScanEngineKind.SylvodeSd));
    }

    // -------------------------------------------------------------------------
    // 6. Hash Reputation Client (Offline-by-default, SHA-256-only)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task HashReputationClient_RefusesOfflineAndInvalidHashesWithoutNetwork()
    {
        var ct = TestContext.Current.CancellationToken;
        var handler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HashReputationClient(
            new Uri("https://example.invalid/api/v3/files"),
            httpHandler: handler);

        const string validHash = "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855";

        var offline = await client.LookupSha256Async(validHash, cancel: ct);
        Assert.Equal(HashReputationStatus.OfflineRefused, offline.Status);
        Assert.Equal(0, handler.CallCount);

        var badPath = await client.LookupSha256Async(@"C:\secret\file.exe", allowOnlineLookup: true, cancel: ct);
        Assert.Equal(HashReputationStatus.InvalidHash, badPath.Status);
        Assert.Equal(0, handler.CallCount);

        var tooShort = await client.LookupSha256Async("deadbeef", allowOnlineLookup: true, cancel: ct);
        Assert.Equal(HashReputationStatus.InvalidHash, tooShort.Status);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task HashReputationClient_SendsOnlyLowercaseSha256Hash_AndParsesResponses()
    {
        var ct = TestContext.Current.CancellationToken;
        const string validUpperHash = "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855";
        var expectedLower = validUpperHash.ToLowerInvariant();

        var vtJson = """
            {"data":{"attributes":{"last_analysis_stats":{"malicious":3,"suspicious":1,"undetected":60,"harmless":6}}}}
            """;
        var handler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(vtJson, Encoding.UTF8, "application/json"),
        });

        using var client = new HashReputationClient(
            new Uri("https://example.invalid/api/v3/files"),
            apiKey: "test-key",
            providerName: "MockVT",
            httpHandler: handler);

        var found = await client.LookupSha256Async(validUpperHash, allowOnlineLookup: true, cancel: ct);
        Assert.Equal(HashReputationStatus.Found, found.Status);
        Assert.Equal(expectedLower, found.Sha256);
        Assert.Equal(4, found.Positives);
        Assert.Equal(70, found.TotalEngines);
        Assert.Equal(1, handler.CallCount);
        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Equal($"https://example.invalid/api/v3/files/{expectedLower}", handler.LastRequest.RequestUri!.AbsoluteUri);
        Assert.Empty(handler.LastRequest.RequestUri.Query);
        Assert.Null(handler.LastRequest.Content);

        var notFoundHandler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var notFoundClient = new HashReputationClient(
            new Uri("https://example.invalid/api/v3/files"),
            httpHandler: notFoundHandler);
        var nf = await notFoundClient.LookupSha256Async(validUpperHash, allowOnlineLookup: true, cancel: ct);
        Assert.Equal(HashReputationStatus.NotFound, nf.Status);
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private sealed class FakeAdapter(
        ScanEngineKind kind,
        bool available,
        IReadOnlyList<EngineScanFinding>? findings = null,
        bool throwOnScan = false) : IScanEngineAdapter
    {
        public int ScanCalls { get; private set; }
        public ScanEngineKind Kind => kind;

        public EngineAvailability CheckAvailability() =>
            new(kind, available, Detail: available ? "ready" : "missing");

        public Task<EngineRunReport> ScanAsync(string targetPath, CancellationToken cancel = default)
        {
            ScanCalls++;
            if (throwOnScan)
            {
                throw new InvalidOperationException("Simulated adapter failure");
            }

            var now = DateTimeOffset.UtcNow;
            return Task.FromResult(new EngineRunReport(kind, EngineRunStatus.Completed, 0, findings ?? [], now, now));
        }
    }

    private sealed class RecordingHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            return Task.FromResult(responder(request));
        }
    }
}
