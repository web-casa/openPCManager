using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenPCManager.Core;
using OpenPCManager.Core.Diagnostics;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Security;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

[Collection("RulePackSignScript")]
public sealed class V051PerfAndReleaseTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-v051-s1-");

    public void Dispose()
    {
        try
        {
            _tempDir.Delete(recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void StreamingPeAnalyzer_ReadsRealPeAndManagedAssembly()
    {
        var analyzer = new PeDependencyAnalyzer();

        var managedPath = typeof(PeDependencyAnalyzer).Assembly.Location;
        var managedReport = analyzer.Analyze(managedPath);
        Assert.True(managedReport.IsValidPe, managedReport.Error);
        Assert.True(managedReport.IsDotNetManaged);

        var kernel32Path = Path.Combine(Environment.SystemDirectory, "kernel32.dll");
        if (File.Exists(kernel32Path))
        {
            var nativeReport = analyzer.AnalyzeCancellable(kernel32Path, cancel: TestContext.Current.CancellationToken);
            Assert.True(nativeReport.IsValidPe, nativeReport.Error);
            Assert.False(nativeReport.IsDotNetManaged);
            Assert.NotEmpty(nativeReport.Dependencies);
        }
    }

    [Fact]
    public void StreamingPeAnalyzer_LargePaddedPe_DoesNotAllocateWholeFile()
    {
        const int targetFileSize = 20 * 1024 * 1024; // 20 MB (>16 MB)
        var peBytes = BuildMinimalPeWithImport(Machine.Amd64, isPe64: true, "KERNEL32.dll", "CreateFileW");
        var largePath = Path.Combine(_tempDir.FullName, "large-padded.exe");
        using (var fs = new FileStream(largePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            fs.Write(peBytes);
            fs.SetLength(targetFileSize);
        }

        Assert.Equal(targetFileSize, new FileInfo(largePath).Length);

        var analyzer = new PeDependencyAnalyzer();
        // Warm up JIT/static metadata before measuring allocations.
        var warmup = analyzer.Analyze(largePath);
        Assert.True(warmup.IsValidPe, warmup.Error);

        var beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        var report = analyzer.Analyze(largePath);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;

        Assert.True(report.IsValidPe, report.Error);
        Assert.Equal(PeArchitecture.X64, report.Architecture);
        var dep = Assert.Single(report.Dependencies);
        Assert.Equal("KERNEL32.dll", dep.Name);
        Assert.Equal(PeDependencyStatus.KnownDll, dep.Status);
        Assert.Equal(["CreateFileW"], dep.ImportedFunctions);

        // Streaming analyzer must not allocate the 20 MB image on the heap/LOH.
        Assert.True(allocated < 2 * 1024 * 1024, $"Expected < 2 MB allocated for 20 MB PE, got {allocated} bytes.");
    }

    [Fact]
    public void StreamingPeAnalyzer_RespectsCancellationAndRejectsUncAndReparse()
    {
        var pePath = Path.Combine(_tempDir.FullName, "sample.exe");
        File.WriteAllBytes(pePath, BuildMinimalPeWithImport(Machine.Amd64, isPe64: true, "KERNEL32.dll", "ExitProcess"));

        IPeDependencyAnalyzer analyzer = new PeDependencyAnalyzer();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = analyzer.AnalyzeCancellable(pePath, cancel: cts.Token);
        Assert.False(cancelled.IsValidPe);
        Assert.Equal("Operation cancelled.", cancelled.Error);

        var uncReport = analyzer.Analyze(@"\\nonexistent-server\share\sample.exe");
        Assert.False(uncReport.IsValidPe);
        Assert.Contains("UNC", uncReport.Error, StringComparison.OrdinalIgnoreCase);

        var linkPath = Path.Combine(_tempDir.FullName, "link.exe");
        var createdLink = false;
        try
        {
            File.CreateSymbolicLink(linkPath, pePath);
            createdLink = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Non-elevated accounts without Developer Mode cannot create file symlinks; test directory junction below.
        }

        if (createdLink)
        {
            var symReport = analyzer.Analyze(linkPath);
            Assert.False(symReport.IsValidPe);
            Assert.Contains("reparse", symReport.Error, StringComparison.OrdinalIgnoreCase);
        }

        var targetDir = Path.Combine(_tempDir.FullName, "junction-target");
        Directory.CreateDirectory(targetDir);
        var realFileInDir = Path.Combine(targetDir, "inner.exe");
        File.Copy(pePath, realFileInDir);

        var junctionDir = Path.Combine(_tempDir.FullName, "junction-link");
        if (TryCreateDirectoryJunction(junctionDir, targetDir))
        {
            var junctionFile = Path.Combine(junctionDir, "inner.exe");
            var junctionReport = analyzer.Analyze(junctionFile);
            Assert.False(junctionReport.IsValidPe);
            Assert.Contains("reparse", junctionReport.Error, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void DpapiHashReputationStore_RoundTripsEncryptsAndClears()
    {
        var storePath = Path.Combine(_tempDir.FullName, "cfg", "hash-reputation.dat");
        var store = new DpapiHashReputationStore(storePath);

        var initial = store.Load();
        Assert.False(initial.Enabled);
        Assert.Null(initial.EndpointBaseUrl);
        Assert.False(initial.HasApiKey);

        const string secretKey = "vt-test-secret-api-key-051";
        const string endpoint = "https://www.virustotal.com/api/v3/files";
        store.Save(enabled: true, endpointBaseUrl: endpoint, providerName: "VirusTotal", apiKey: secretKey);

        Assert.True(File.Exists(storePath));
        var rawBytes = File.ReadAllBytes(storePath);
        Assert.DoesNotContain(secretKey, Encoding.UTF8.GetString(rawBytes), StringComparison.Ordinal);

        var publicConfig = store.Load();
        Assert.True(publicConfig.Enabled);
        Assert.Equal(endpoint, publicConfig.EndpointBaseUrl);
        Assert.Equal("VirusTotal", publicConfig.ProviderName);
        Assert.True(publicConfig.HasApiKey);

        var creds = store.LoadCredentials();
        Assert.True(creds.Enabled);
        Assert.Equal(new Uri(endpoint), creds.EndpointBaseUri);
        Assert.Equal("VirusTotal", creds.ProviderName);
        Assert.Equal(secretKey, creds.ApiKey);

        store.Clear();
        Assert.False(File.Exists(storePath));
        var afterClear = store.Load();
        Assert.False(afterClear.Enabled);
        Assert.False(afterClear.HasApiKey);
        Assert.Null(store.LoadCredentials().ApiKey);
    }

    [Theory]
    [InlineData("http://www.virustotal.com/api/v3/files")]
    [InlineData("https://127.0.0.1/api/v3/files")]
    [InlineData("https://127.0.0.42:8443/api")]
    [InlineData("https://[::1]/api")]
    [InlineData("https://localhost/api")]
    [InlineData("https://sub.localhost/api")]
    [InlineData("https://0.0.0.0/api")]
    [InlineData("https://user:pass@example.com/api")]
    [InlineData("https://example.com/api?token=abc")]
    [InlineData("https://example.com/api#frag")]
    [InlineData("https://example.com/api\r\nX-Test: 1")]
    [InlineData("not-a-url")]
    [InlineData("")]
    public void DpapiHashReputationStore_RejectsUnsafeEndpointUrls(string badUrl)
    {
        var storePath = Path.Combine(_tempDir.FullName, "reject", "hash-reputation.dat");
        var store = new DpapiHashReputationStore(storePath);

        Assert.False(HashReputationConfigPolicy.TryValidateEndpointBaseUrl(badUrl, out _, out _));
        Assert.Throws<ArgumentException>(() => store.Save(enabled: true, badUrl, "Test", "key"));
        Assert.False(File.Exists(storePath));
    }

    [Fact]
    public void DpapiHashReputationStore_CorruptFileReturnsDisabledDefault()
    {
        var storePath = Path.Combine(_tempDir.FullName, "corrupt", "hash-reputation.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(storePath)!);
        File.WriteAllBytes(storePath, [0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x02, 0x03, 0x04]);

        var store = new DpapiHashReputationStore(storePath);
        var config = store.Load();
        Assert.False(config.Enabled);
        Assert.Null(config.EndpointBaseUrl);
        Assert.False(config.HasApiKey);

        var creds = store.LoadCredentials();
        Assert.False(creds.Enabled);
        Assert.Null(creds.EndpointBaseUri);
        Assert.Null(creds.ApiKey);
    }

    [Fact]
    public void RulePackSignCli_EndToEnd_KeygenSignVerifyAndStoreImport()
    {
        var repoRoot = FindRepoRoot();
        var scriptSource = Path.Combine(repoRoot, "tools", "rulepack-sign.cs");
        Assert.True(File.Exists(scriptSource), $"Missing {scriptSource}");

        // Copy rulepack-sign.cs into temp dir so running dotnet never creates tools/packages.lock.json in the repo.
        var workDir = Path.Combine(_tempDir.FullName, "sign-work");
        var keyDir = Path.Combine(_tempDir.FullName, "keys");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(keyDir);

        var tempScript = Path.Combine(workDir, "rulepack-sign.cs");
        File.Copy(scriptSource, tempScript);

        var privPem = Path.Combine(keyDir, "priv.pem");
        var pubPem = Path.Combine(keyDir, "pub.pem");
        var choicesPath = Path.Combine(workDir, "choices.json");
        var iniPath = Path.Combine(workDir, "rules.ini");
        var packPath = Path.Combine(workDir, "test-pack.opcm-rules.json");

        File.WriteAllText(choicesPath, JsonSerializer.Serialize(new[]
        {
            new
            {
                entry = "V051 Test Cache",
                id = "app.v051.testcache",
                risk = "low",
                needsNetwork = false,
                action = "delete",
                minAgeDays = 0,
            },
        }));

        File.WriteAllText(iniPath, """
            [V051 Test Cache]
            Section=Applications
            DetectFile=%LocalAppData%\V051TestApp
            FileKey1=%LocalAppData%\V051TestApp\Cache|*.*|RECURSE
            """);

        var dotnetExe = ResolveDotNetExe();

        var keygen = RunProcess(dotnetExe, ["run", tempScript, "--", "keygen", privPem, pubPem, repoRoot], workDir);
        Assert.True(keygen.ExitCode == 0, $"keygen failed ({keygen.ExitCode}): {keygen.StdErr}\n{keygen.StdOut}");
        Assert.True(File.Exists(privPem));
        Assert.True(File.Exists(pubPem));

        var revision = RulePackPolicy.BuiltInRevision + 1;
        var sign = RunProcess(
            dotnetExe,
            ["run", tempScript, "--", "sign", privPem, "v051-test-key", revision.ToString(), "7.1", choicesPath, iniPath, packPath, "30", "0.5.0"],
            workDir);
        Assert.True(sign.ExitCode == 0, $"sign failed ({sign.ExitCode}): {sign.StdErr}\n{sign.StdOut}");
        Assert.True(File.Exists(packPath));

        var cliVerify = RunProcess(dotnetExe, ["run", tempScript, "--", "verify", packPath, pubPem], workDir);
        Assert.True(cliVerify.ExitCode == 0, $"verify failed ({cliVerify.ExitCode}): {cliVerify.StdErr}\n{cliVerify.StdOut}");

        var trustedKeys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["v051-test-key"] = File.ReadAllText(pubPem),
        };

        var packBytes = File.ReadAllBytes(packPath);
        var verified = RulePackVerifier.VerifyAndBuild(
            packBytes,
            trustedKeys,
            Winapp2Rules.TryReadStrict,
            RuleCatalog.CoreProtectedRuleIds,
            TimeProvider.System,
            minExclusiveRevision: RulePackPolicy.BuiltInRevision);
        Assert.Equal(RulePackStatus.Ok, verified.Status);
        Assert.NotNull(verified.Pack);
        Assert.Equal("app.v051.testcache", Assert.Single(verified.Pack.PackRules).Id);

        var storePath = Path.Combine(workDir, "active-pack.opcm-rules.json");
        var store = new RulePackStore(storePath, trustedKeys, TimeProvider.System);
        var (importStatus, active) = store.ImportFile(packPath);
        Assert.Equal(RulePackStatus.Ok, importStatus);
        Assert.NotNull(active.ActivePack);
        Assert.Equal(revision, active.ActivePack.Revision);
        Assert.Contains(active.Rules, r => r.Id == "app.v051.testcache");
    }

    [Fact]
    public void WingetManifestsAndPublishScript_MatchVersion051()
    {
        var repoRoot = FindRepoRoot();
        var propsText = File.ReadAllText(Path.Combine(repoRoot, "Directory.Build.props"));
        var versionMatch = System.Text.RegularExpressions.Regex.Match(propsText, @"<Version>([^<]+)</Version>");
        Assert.True(versionMatch.Success);
        var ver = versionMatch.Groups[1].Value;

        var wingetDir = Path.Combine(repoRoot, "packaging", "winget");
        string[] manifestFiles =
        [
            "WebCasa.openPCManager.yaml",
            "WebCasa.openPCManager.installer.yaml",
            "WebCasa.openPCManager.locale.en-US.yaml",
            "WebCasa.openPCManager.locale.zh-CN.yaml",
        ];

        foreach (var file in manifestFiles)
        {
            var path = Path.Combine(wingetDir, file);
            Assert.True(File.Exists(path), $"Missing WinGet manifest: {path}");
            var text = File.ReadAllText(path);
            Assert.Contains($"PackageVersion: {ver}", text, StringComparison.Ordinal);
            Assert.DoesNotContain("0.4.0", text, StringComparison.Ordinal);
            Assert.DoesNotContain("0.5.0", text, StringComparison.Ordinal);
        }

        var installerText = File.ReadAllText(Path.Combine(wingetDir, "WebCasa.openPCManager.installer.yaml"));
        Assert.Contains($"v{ver}/openPCManager-{ver}-win-x64-setup.exe", installerText, StringComparison.Ordinal);
        Assert.Contains($"v{ver}/openPCManager-{ver}-win-arm64-setup.exe", installerText, StringComparison.Ordinal);
        Assert.Matches(
            new Regex($@"openPCManager-{Regex.Escape(ver)}-win-x64-setup\.exe\r?\n\s*InstallerSha256:\s*(?:REPLACE_WITH_SHA256_WIN_X64_SETUP|[0-9A-F]{{64}})\b", RegexOptions.CultureInvariant),
            installerText);
        Assert.Matches(
            new Regex($@"openPCManager-{Regex.Escape(ver)}-win-arm64-setup\.exe\r?\n\s*InstallerSha256:\s*(?:REPLACE_WITH_SHA256_WIN_ARM64_SETUP|[0-9A-F]{{64}})\b", RegexOptions.CultureInvariant),
            installerText);

        var publishScript = File.ReadAllText(Path.Combine(repoRoot, "tools", "publish.ps1"));
        Assert.Contains($"$AppVersion = '{ver}'", publishScript, StringComparison.Ordinal);
        Assert.Contains("winget-hashes.txt", publishScript, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenPCManager.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate OpenPCManager.slnx repository root.");
    }

    private static string ResolveDotNetExe()
    {
        var localDotNet = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft",
            "dotnet",
            "dotnet.exe");
        return File.Exists(localDotNet) ? localDotNet : "dotnet";
    }

    private static (int ExitCode, string StdOut, string StdErr) RunProcess(string fileName, string[] args, string workingDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {fileName}");
        var stdOut = proc.StandardOutput.ReadToEnd();
        var stdErr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return (proc.ExitCode, stdOut, stdErr);
    }

    private static bool TryCreateDirectoryJunction(string junctionPath, string targetPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add("mklink");
        psi.ArgumentList.Add("/J");
        psi.ArgumentList.Add(junctionPath);
        psi.ArgumentList.Add(targetPath);

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return false;
        }

        proc.WaitForExit();
        return proc.ExitCode == 0 && Directory.Exists(junctionPath);
    }

    private static byte[] BuildMinimalPeWithImport(Machine machine, bool isPe64, string dllName, string functionName)
    {
        const int sectionFileOffset = 0x200;
        const int sectionRva = 0x1000;
        const int sectionSize = 0x1000;
        var buf = new byte[sectionFileOffset + sectionSize];
        var span = buf.AsSpan();

        span[0] = (byte)'M';
        span[1] = (byte)'Z';
        const int peOffset = 0x80;
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(0x3C, 4), peOffset);

        span[peOffset] = (byte)'P';
        span[peOffset + 1] = (byte)'E';

        var coff = peOffset + 4;
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(coff, 2), (ushort)machine);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(coff + 2, 2), 1);
        var optSize = isPe64 ? 240 : 224;
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(coff + 16, 2), (ushort)optSize);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(coff + 18, 2), 0x0102);

        var opt = coff + 20;
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(opt, 2), isPe64 ? (ushort)0x20B : (ushort)0x10B);
        if (isPe64)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(opt + 24, 8), 0x0000_0001_4000_0000ul);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 32, 4), 0x1000);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 36, 4), 0x200);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 56, 4), 0x2000);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 60, 4), sectionFileOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 108, 4), 16);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 28, 4), 0x0040_0000u);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 32, 4), 0x1000);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 36, 4), 0x200);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 56, 4), 0x2000);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 60, 4), sectionFileOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(opt + 92, 4), 16);
        }

        var dataDirOffset = opt + (isPe64 ? 112 : 96);
        var sec = opt + optSize;
        Encoding.ASCII.GetBytes(".rdata").CopyTo(span.Slice(sec, 8));
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sec + 8, 4), sectionSize);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sec + 12, 4), sectionRva);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sec + 16, 4), sectionSize);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sec + 20, 4), sectionFileOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(sec + 36, 4), 0x4000_0040);

        static int ToRva(int fileOffset) => sectionRva + (fileOffset - sectionFileOffset);

        const int descOffset = sectionFileOffset;
        const int nameOffset = descOffset + 64;
        var dllBytes = Encoding.ASCII.GetBytes(dllName);
        dllBytes.CopyTo(span.Slice(nameOffset, dllBytes.Length));

        const int iltOffset = nameOffset + 64;
        const int hintOffset = iltOffset + 32;
        var fnBytes = Encoding.ASCII.GetBytes(functionName);
        fnBytes.CopyTo(span.Slice(hintOffset + 2, fnBytes.Length));

        if (isPe64)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(iltOffset, 8), (uint)ToRva(hintOffset));
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(iltOffset, 4), (uint)ToRva(hintOffset));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(descOffset, 4), (uint)ToRva(iltOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(descOffset + 12, 4), (uint)ToRva(nameOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(descOffset + 16, 4), (uint)ToRva(iltOffset));

        var dir1 = dataDirOffset + 8;
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(dir1, 4), ToRva(descOffset));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(dir1 + 4, 4), 40);

        return buf;
    }
}
