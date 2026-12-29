using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using OpenPCManager.Cli;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

[CollectionDefinition("RulePackSignScript", DisableParallelization = true)]
public sealed class RulePackSignScriptCollection;

[Collection("RulePackSignScript")]
public sealed class StageV04M3Tests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-v04m3-");

    public void Dispose() => _tempDir.Delete(recursive: true);

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenPCManager.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("Repository root not found.");
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPowerShell(string scriptPath, params string[] args)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return (proc.ExitCode, stdout, stderr);
    }

    [Fact]
    public void RulePackSignScript_KeyGenSignVerify_InteropWithRulePackVerifier()
    {
        var repoRoot = FindRepoRoot();
        var script = Path.Combine(repoRoot, "tools", "rulepack-sign.ps1");
        Assert.True(File.Exists(script));

        var privKey = Path.Combine(_tempDir.FullName, "keys", "test-priv.pem");
        var pubKey = Path.Combine(_tempDir.FullName, "keys", "test-pub.pem");
        var choicesPath = Path.Combine(_tempDir.FullName, "choices.json");
        var iniPath = Path.Combine(_tempDir.FullName, "pack.ini");
        var packPath = Path.Combine(_tempDir.FullName, "out.opcm-rules.json");

        File.WriteAllText(choicesPath, """
            [
              {
                "entry": "Sample Sign Cache",
                "id": "app.samplesign.cache",
                "risk": "low",
                "needsNetwork": false
              }
            ]
            """);
        File.WriteAllText(iniPath, """
            [Sample Sign Cache]
            Section=Applications
            DetectFile=%LocalAppData%\SampleSign
            FileKey1=%LocalAppData%\SampleSign\Cache|*.*|RECURSE
            """);

        // 1. Refuse writing private key inside repo root.
        var badPriv = Path.Combine(repoRoot, "forbidden-private-key.pem");
        var refused = RunPowerShell(script, "-Action", "KeyGen", "-PrivateKey", badPriv, "-PublicKey", pubKey);
        Assert.NotEqual(0, refused.ExitCode);
        Assert.False(File.Exists(badPriv));

        // 2. KeyGen outside repo succeeds without printing key material.
        var kg = RunPowerShell(script, "-Action", "KeyGen", "-PrivateKey", privKey, "-PublicKey", pubKey);
        Assert.True(kg.ExitCode == 0, $"KeyGen failed: {kg.StdErr}\n{kg.StdOut}");
        Assert.DoesNotContain("BEGIN PRIVATE KEY", kg.StdOut);
        Assert.True(File.Exists(privKey));
        Assert.True(File.Exists(pubKey));

        // 3. Sign rev > BuiltInRevision succeeds.
        var rev = RulePackPolicy.BuiltInRevision + 1;
        var sign = RunPowerShell(
            script,
            "-Action", "Sign",
            "-PrivateKey", privKey,
            "-KeyId", "ci-test-key",
            "-Revision", rev.ToString(),
            "-RulesVersion", $"{rev}.0",
            "-ChoicesJson", choicesPath,
            "-IniPath", iniPath,
            "-OutPack", packPath,
            "-ValidDays", "30",
            "-MinAppVersion", "0.4.0");
        Assert.True(sign.ExitCode == 0, $"Sign failed: {sign.StdErr}\n{sign.StdOut}");
        Assert.True(File.Exists(packPath));

        // 4. Script Verify succeeds.
        var verify = RunPowerShell(script, "-Action", "Verify", "-PackPath", packPath, "-PublicKey", pubKey);
        Assert.True(verify.ExitCode == 0, $"Verify failed: {verify.StdErr}\n{verify.StdOut}");
        Assert.Contains("VALID", verify.StdOut);

        // 5. Real C# RulePackVerifier accepts the exact signed envelope.
        var trusted = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ci-test-key"] = File.ReadAllText(pubKey),
        };
        var result = RulePackVerifier.VerifyAndBuild(
            File.ReadAllBytes(packPath),
            trusted,
            Winapp2Rules.TryReadStrict,
            RuleCatalog.CoreProtectedRuleIds,
            TimeProvider.System,
            RulePackPolicy.BuiltInRevision);

        Assert.Equal(RulePackStatus.Ok, result.Status);
        Assert.NotNull(result.Pack);
        Assert.Equal("app.samplesign.cache", Assert.Single(result.Pack.PackRules).Id);

        // Confirm default public key still parses as valid P-256.
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(RulePackPolicy.DefaultPublicKeyPem);
        Assert.Equal(256, ecdsa.KeySize);
    }

    [Fact]
    public void WingetManifestTemplates_ExistAndMatchPackageMetadata()
    {
        var repoRoot = FindRepoRoot();
        var wingetDir = Path.Combine(repoRoot, "packaging", "winget");
        string[] files =
        [
            "WebCasa.openPCManager.yaml",
            "WebCasa.openPCManager.installer.yaml",
            "WebCasa.openPCManager.locale.en-US.yaml",
            "WebCasa.openPCManager.locale.zh-CN.yaml",
        ];

        var propsText = File.ReadAllText(Path.Combine(repoRoot, "Directory.Build.props"));
        var versionMatch = System.Text.RegularExpressions.Regex.Match(propsText, @"<Version>([^<]+)</Version>");
        Assert.True(versionMatch.Success, "Missing <Version> in Directory.Build.props");
        var expectedVersion = versionMatch.Groups[1].Value.Trim();

        foreach (var file in files)
        {
            var path = Path.Combine(wingetDir, file);
            Assert.True(File.Exists(path), $"Missing winget manifest: {path}");
            var text = File.ReadAllText(path);
            Assert.Contains("PackageIdentifier: WebCasa.openPCManager", text);
            Assert.Contains($"PackageVersion: {expectedVersion}", text);
            Assert.DoesNotContain("BEGIN PRIVATE KEY", text);
        }

        var installer = File.ReadAllText(Path.Combine(wingetDir, "WebCasa.openPCManager.installer.yaml"));
        Assert.Contains("{8F5E3F0A-5E42-4D1B-9A39-9B0C1E2D7A41}_is1", installer);
        Assert.Contains("Architecture: x64", installer);
        Assert.Contains("Architecture: arm64", installer);
    }

    [Fact]
    public void LiveReadOnlyPcctlService_NetworkAndHardware_ReturnValidRedactedJson()
    {
        var userName = Environment.UserName;
        var scansDir = Path.Combine(_tempDir.FullName, "scans");
        var service = new ReadOnlyPcctlService(
            new Scanner(new FileReader(), FileReader.KnownFolder, TimeProvider.System),
            new SnapshotStore(scansDir, TimeProvider.System, FileReader.KnownFolder),
            RuleCatalog.All,
            "S-1-test",
            userName,
            networkReader: new NetworkDiagnosticsManager(),
            hardwareReader: new HardwareReader());

        var net = service.GetNetworkStatus();
        Assert.True(net.Ok, net.ErrorMessage);
        using (var doc = JsonDocument.Parse(net.JsonPayload!))
        {
            Assert.Equal("network_status", doc.RootElement.GetProperty("kind").GetString());
        }
        Assert.DoesNotContain(userName, net.JsonPayload!, StringComparison.OrdinalIgnoreCase);

        var hw = service.GetHardwareHealth();
        Assert.True(hw.Ok, hw.ErrorMessage);
        using (var doc = JsonDocument.Parse(hw.JsonPayload!))
        {
            Assert.Equal("hardware_health", doc.RootElement.GetProperty("kind").GetString());
            Assert.True(doc.RootElement.GetProperty("memory").GetProperty("totalBytes").GetInt64() > 0);
        }
        Assert.DoesNotContain(userName, hw.JsonPayload!, StringComparison.OrdinalIgnoreCase);
    }
}
