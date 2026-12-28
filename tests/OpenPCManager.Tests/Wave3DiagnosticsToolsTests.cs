using System.Text;
using OpenPCManager.Core.Tools;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave3DiagnosticsToolsTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-wave3-wz-");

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
    // 1. EnvPathManager (diagnostics, corrupt-backup refusal, safe rollback)
    // -------------------------------------------------------------------------

    [Fact]
    public void EnvPathManager_Analyze_DetectsMissingDuplicatesAndRelativeEntries()
    {
        var existingDir = _tempDir.CreateSubdirectory("ExistingBin").FullName;
        var missingDir = Path.Combine(_tempDir.FullName, "DoesNotExist");
        var rawPath = string.Join(
            ';',
            existingDir,
            existingDir.ToUpperInvariant() + "\\",
            missingDir,
            @"relative\tools",
            "%MY_CUSTOM_BIN%");

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MY_CUSTOM_BIN"] = existingDir,
        };

        var manager = new EnvPathManager(
            readPath: scope => scope == EnvPathScope.User ? rawPath : string.Empty,
            writePath: (_, _) => throw new InvalidOperationException("Analyze must never write PATH."),
            expandVariables: s => env.Aggregate(s, (acc, kv) => acc.Replace($"%{kv.Key}%", kv.Value, StringComparison.OrdinalIgnoreCase)));

        var diag = manager.Analyze(EnvPathScope.User);
        Assert.Equal(EnvPathScope.User, diag.Scope);
        Assert.Equal(5, diag.Entries.Count);

        Assert.Equal(EnvPathEntryIssue.None, diag.Entries[0].Issues);
        Assert.Equal(EnvPathEntryIssue.Duplicate, diag.Entries[1].Issues);
        Assert.Equal(EnvPathEntryIssue.MissingDirectory, diag.Entries[2].Issues);
        Assert.Equal(EnvPathEntryIssue.RelativePath, diag.Entries[3].Issues);
        Assert.Equal(EnvPathEntryIssue.Duplicate, diag.Entries[4].Issues);

        Assert.Equal(1, diag.MissingDirectoryCount);
        Assert.Equal(2, diag.DuplicateCount);
        Assert.Equal(1, diag.RelativePathCount);
        Assert.Equal(4, diag.IssueCount);
    }

    [Fact]
    public void EnvPathManager_BackupStore_RefusesToOverwriteCorruptFile()
    {
        var backupFile = Path.Combine(_tempDir.FullName, "path-backups.json");
        const string corruptContent = "{ this is not valid json !!!";
        File.WriteAllText(backupFile, corruptContent);

        var manager = new EnvPathManager(
            readPath: _ => @"C:\Tools\Bin",
            writePath: (_, _) => { });

        var result = manager.CreateBackup(EnvPathScope.User, backupFile, "attempt");
        Assert.False(result.Succeeded);
        Assert.Contains("corrupt", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(corruptContent, File.ReadAllText(backupFile));

        Assert.False(manager.TryLoadBackups(backupFile, out _, out var loadErr));
        Assert.NotNull(loadErr);

        var rollback = manager.Rollback(backupFile, "any-id");
        Assert.False(rollback.Succeeded);
    }

    [Fact]
    public void EnvPathManager_BackupAndRollback_RoundTripsUsingFakeRegistry()
    {
        var backupFile = Path.Combine(_tempDir.FullName, "env-backup.json");
        var state = new Dictionary<EnvPathScope, string>
        {
            [EnvPathScope.User] = @"C:\Alpha;C:\Beta",
            [EnvPathScope.Machine] = @"C:\Windows\System32",
        };
        var now = new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

        var manager = new EnvPathManager(
            readPath: scope => state[scope],
            writePath: (scope, value) => state[scope] = value,
            clock: () => now);

        var firstBackup = manager.CreateBackup(EnvPathScope.User, backupFile, "before edit");
        Assert.True(firstBackup.Succeeded);
        Assert.NotNull(firstBackup.Record);

        state[EnvPathScope.User] = @"C:\Changed";
        now = now.AddMinutes(5);
        var secondBackup = manager.CreateBackup(EnvPathScope.User, backupFile, "after edit");
        Assert.True(secondBackup.Succeeded);

        Assert.True(manager.TryLoadBackups(backupFile, out var records, out var error));
        Assert.Null(error);
        Assert.Equal(2, records.Count);

        var rollback = manager.Rollback(backupFile, firstBackup.Record!.BackupId);
        Assert.True(rollback.Succeeded);
        Assert.Equal(EnvPathScope.User, rollback.Scope);
        Assert.Equal(@"C:\Alpha;C:\Beta", state[EnvPathScope.User]);
        Assert.Equal(@"C:\Windows\System32", state[EnvPathScope.Machine]);
    }

    [Fact]
    public void EnvPathManager_BackupStore_RefusesWrongSchemaVersion()
    {
        var backupFile = Path.Combine(_tempDir.FullName, "wrong-schema.json");
        const string badSchema = """{"schemaVersion":99,"records":[]}""";
        File.WriteAllText(backupFile, badSchema);

        var manager = new EnvPathManager(
            readPath: _ => @"C:\Tools",
            writePath: (_, _) => { });

        var result = manager.CreateBackup(EnvPathScope.User, backupFile);
        Assert.False(result.Succeeded);
        Assert.Equal(badSchema, File.ReadAllText(backupFile));
    }

    // -------------------------------------------------------------------------
    // 2. RegFileParser (v4/v5, UTF-16LE, UTF-8, continuations, risk tags, cap)
    // -------------------------------------------------------------------------

    [Fact]
    public void RegFileParser_ParsesV5Utf16LeWithLineContinuationsAndEscapes()
    {
        const string content = """
            Windows Registry Editor Version 5.00

            ; Sample comment
            [HKEY_CURRENT_USER\Software\Example\Demo]
            @="Default \"Value\""
            "InstallPath"="C:\\Program Files\\Demo"
            "Enabled"=dword:00000001
            "Payload"=hex:01,02,03,04,\
              05,06,07,08
            "Expanded"=hex(2):25,00,53,00,79,00,73,00,00,00
            "Obsolete"=-
            """;

        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(content)).ToArray();
        var filePath = Path.Combine(_tempDir.FullName, "sample-v5.reg");
        File.WriteAllBytes(filePath, bytes);

        var result = RegFileParser.ParseFile(filePath);
        Assert.True(result.Succeeded, result.Error);
        var doc = result.Document!;
        Assert.Equal(RegFileFormat.Version500, doc.Format);
        Assert.Equal(1, doc.KeyCount);
        Assert.Equal(6, doc.ValueCount);
        Assert.Equal(0, doc.DeleteKeyCount);
        Assert.Equal(1, doc.DeleteValueCount);
        Assert.Equal(RegRiskLevel.Medium, doc.HighestRisk);

        var key = doc.Keys[0];
        Assert.Equal(@"HKEY_CURRENT_USER\Software\Example\Demo", key.Path);
        Assert.True(key.Values[0].IsDefault);
        Assert.Equal("Default \"Value\"", key.Values[0].DisplayData);
        Assert.Equal(@"C:\Program Files\Demo", key.Values[1].DisplayData);
        Assert.Equal(RegValueKind.DWord, key.Values[2].Kind);
        Assert.Contains("0x00000001", key.Values[2].DisplayData, StringComparison.Ordinal);
        Assert.Equal(RegValueKind.Binary, key.Values[3].Kind);
        Assert.Contains("05 06 07 08", key.Values[3].DisplayData, StringComparison.Ordinal);
        Assert.Equal(RegValueKind.ExpandString, key.Values[4].Kind);
        Assert.Equal("%Sys", key.Values[4].DisplayData);
        Assert.True(key.Values[5].IsDelete);
        Assert.Equal(RegRiskLevel.Medium, key.Values[5].RiskLevel);
    }

    [Fact]
    public void RegFileParser_ParsesV4Utf8AndAssignsRiskTags()
    {
        const string content = """
            REGEDIT4

            [HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Run]
            "Updater"="C:\\evil.exe"

            [HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\notepad.exe]
            "Debugger"="C:\\dbg.exe"

            [HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\MySvc]
            "Start"=dword:00000004

            [HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows Defender]
            "DisableAntiSpyware"=dword:00000001

            [HKEY_CURRENT_USER\Software\Classes\*\Shell\OpenWithTool]
            @="Open"

            [HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon]
            "Shell"="explorer.exe"

            [-HKEY_CURRENT_USER\Software\OldApp]
            """;

        var result = RegFileParser.ParseBytes(Encoding.UTF8.GetBytes(content));
        Assert.True(result.Succeeded, result.Error);
        var doc = result.Document!;
        Assert.Equal(RegFileFormat.RegEdit4, doc.Format);
        Assert.Equal(RegRiskLevel.High, doc.HighestRisk);
        Assert.Equal(1, doc.DeleteKeyCount);

        Assert.Equal(RegRiskLevel.High, doc.Keys[0].RiskLevel); // Run
        Assert.Equal(RegRiskLevel.High, doc.Keys[1].RiskLevel); // IFEO
        Assert.Equal(RegRiskLevel.Medium, doc.Keys[2].RiskLevel); // Services
        Assert.Equal(RegRiskLevel.High, doc.Keys[3].RiskLevel); // Defender + Policies
        Assert.Equal(RegRiskLevel.Medium, doc.Keys[4].RiskLevel); // Shell
        Assert.Equal(RegRiskLevel.High, doc.Keys[5].RiskLevel); // Winlogon
        Assert.Equal(RegRiskLevel.High, doc.Keys[6].RiskLevel); // Delete key
        Assert.True(doc.Keys[6].IsDelete);
    }

    [Fact]
    public void RegFileParser_EnforcesMaxFileSizeLimitAndHeaderValidation()
    {
        var oversized = new byte[RegFileParser.MaxFileSizeBytes + 1];
        var oversizedResult = RegFileParser.ParseBytes(oversized);
        Assert.False(oversizedResult.Succeeded);
        Assert.Contains("maximum allowed size", oversizedResult.Error, StringComparison.OrdinalIgnoreCase);

        var badHeader = RegFileParser.ParseText("NOT A REG FILE\r\n[HKEY_CURRENT_USER\\Test]");
        Assert.False(badHeader.Succeeded);
        Assert.Contains("header", badHeader.Error, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // 3. FileHashVerifier (streaming SHA-256/SHA-512/MD5 known vectors)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task FileHashVerifier_ComputesKnownVectorsAndComparesInConstantTime()
    {
        var ct = TestContext.Current.CancellationToken;
        var sampleFile = Path.Combine(_tempDir.FullName, "abc.bin");
        await File.WriteAllBytesAsync(sampleFile, "abc"u8.ToArray(), ct);

        const string expectedSha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        const string expectedSha512 = "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f";
        const string expectedMd5 = "900150983cd24fb0d6963f7d28e17f72";

        var verifier = new FileHashVerifier(signatureChecker: _ => AuthenticodeStatus.ValidMicrosoft);

        var all = await verifier.ComputeAllAsync(sampleFile, includeAuthenticode: true, ct);
        Assert.Equal(3, all.FileSizeBytes);
        Assert.Equal(expectedSha256, all.Sha256);
        Assert.Equal(expectedSha512, all.Sha512);
        Assert.Equal(expectedMd5, all.Md5);
        Assert.Equal(AuthenticodeStatus.ValidMicrosoft, all.SignatureStatus);

        // Uppercase + separators normalized properly
        var match = await verifier.VerifyAsync(
            sampleFile,
            "BA78-16BF-8F01-CFEA-4141-40DE-5DAE-2223-B003-61A3-9617-7A9C-B410-FF61-F200-15AD",
            algorithm: null,
            includeAuthenticode: false,
            ct);
        Assert.Equal(FileHashVerificationStatus.Match, match.Status);
        Assert.Equal(FileHashAlgorithm.Sha256, match.Algorithm);

        var mismatch = await verifier.VerifyAsync(
            sampleFile,
            "000016bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            FileHashAlgorithm.Sha256,
            includeAuthenticode: false,
            ct);
        Assert.Equal(FileHashVerificationStatus.Mismatch, mismatch.Status);

        var invalid = await verifier.VerifyAsync(sampleFile, "not-a-hex-digest!", cancellationToken: ct);
        Assert.Equal(FileHashVerificationStatus.InvalidExpectedHash, invalid.Status);

        var missing = await verifier.VerifyAsync(
            Path.Combine(_tempDir.FullName, "missing.bin"),
            expectedMd5,
            cancellationToken: ct);
        Assert.Equal(FileHashVerificationStatus.FileNotFound, missing.Status);
    }

    // -------------------------------------------------------------------------
    // 4. HostsEditorManager (parse, edit, critical warning, backup/restore)
    // -------------------------------------------------------------------------

    [Fact]
    public void HostsEditorManager_ParseSerializeAndCriticalDomainProtection_RoundTripsOnTempFile()
    {
        var hostsPath = Path.Combine(_tempDir.FullName, "hosts");
        var backupDir = Path.Combine(_tempDir.FullName, "hosts-backups");

        const string initial = "# Sample hosts file\r\n\r\n127.0.0.1 localhost\r\n# disabled comment only\r\n10.0.0.5 dev.local # internal\r\n";
        File.WriteAllText(hostsPath, initial, new UTF8Encoding(false));

        var now = new DateTimeOffset(2026, 12, 28, 10, 30, 0, TimeSpan.Zero);
        var manager = new HostsEditorManager(hostsPath, backupDir, clock: () => now);

        var doc = manager.Load();
        Assert.Equal(5, doc.Lines.Count);
        Assert.Equal(HostsLineKind.Comment, doc.Lines[0].Kind);
        Assert.Equal(HostsLineKind.Blank, doc.Lines[1].Kind);
        Assert.Equal(HostsLineKind.Entry, doc.Lines[2].Kind);
        Assert.False(doc.Lines[2].HasCriticalDomainWarning); // loopback localhost is safe
        Assert.Equal(HostsLineKind.Comment, doc.Lines[3].Kind);
        Assert.Equal(HostsLineKind.Entry, doc.Lines[4].Kind);
        Assert.Equal("internal", doc.Lines[4].InlineComment);
        Assert.Equal(initial, HostsEditorManager.Serialize(doc));

        // Critical domain warnings block save unless explicitly allowed
        var riskyDoc = HostsEditorManager.AddEntry(doc, "0.0.0.0", ["windowsupdate.microsoft.com"]);
        riskyDoc = HostsEditorManager.AddEntry(riskyDoc, "1.2.3.4", ["github.com", "mybank.example", "localhost"]);
        riskyDoc = HostsEditorManager.AddEntry(riskyDoc, "0.0.0.0", ["wdcp.microsoft.com"]);
        Assert.True(riskyDoc.HasCriticalWarnings);

        var blockedSave = manager.Save(riskyDoc, createBackupFirst: true, allowCriticalDomains: false);
        Assert.False(blockedSave.Succeeded);
        Assert.Contains(blockedSave.Warnings, w => w.Contains("Windows Update", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(blockedSave.Warnings, w => w.Contains("GitHub", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(blockedSave.Warnings, w => w.Contains("banking", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(blockedSave.Warnings, w => w.Contains("localhost", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(blockedSave.Warnings, w => w.Contains("Defender", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(initial, File.ReadAllText(hostsPath));

        // Safe edit creates backup snapshot and persists cleanly
        var safeDoc = HostsEditorManager.AddEntry(doc, "127.0.0.1", ["app.local"]);
        safeDoc = HostsEditorManager.SetEntryEnabled(safeDoc, 5, enabled: false);
        var saveResult = manager.Save(safeDoc, createBackupFirst: true);
        Assert.True(saveResult.Succeeded, saveResult.Error);
        Assert.NotNull(saveResult.BackupSnapshot);

        var reloaded = manager.Load();
        Assert.Equal(6, reloaded.Lines.Count);
        Assert.False(reloaded.Lines[4].Enabled);
        Assert.True(reloaded.Lines[5].Enabled);
        Assert.Contains("app.local", reloaded.Lines[5].Hostnames!);

        // Restore original snapshot
        var snapshots = manager.ListSnapshots();
        Assert.Single(snapshots);
        now = now.AddSeconds(10);
        var restoreResult = manager.RestoreSnapshot(snapshots[0].SnapshotId, createBackupBeforeRestore: true);
        Assert.True(restoreResult.Succeeded, restoreResult.Error);
        Assert.Equal(initial, File.ReadAllText(hostsPath));
        Assert.Equal(2, manager.ListSnapshots().Count);

        // Path traversal snapshot ID is rejected
        var badRestore = manager.RestoreSnapshot(@"..\..\evil");
        Assert.False(badRestore.Succeeded);
    }
}
