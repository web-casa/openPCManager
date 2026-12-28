using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPCManager.Core.Hardening;
using OpenPCManager.Core.Security;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave1SecurityTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-wave1-sec-");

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

    [Theory]
    [InlineData(@"*", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonWildcardAll)]
    [InlineData(@"*.*", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonWildcardAll)]
    [InlineData(@"C:\", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonWholeDrive)]
    [InlineData(@"D:", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonWholeDrive)]
    [InlineData(@"C:\*", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonWholeDrive)]
    [InlineData(@"C:\Windows", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonSystemRoot)]
    [InlineData(@"%SystemRoot%\System32", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonSystemRoot)]
    [InlineData(@"%USERPROFILE%", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonUserProfileRoot)]
    [InlineData(@"C:\Users\Alice", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonUserProfileRoot)]
    [InlineData(@"C:\Users\Alice\Downloads", DefenderExclusionRisk.High, DefenderExclusionPolicy.ReasonDownloadsFolder)]
    [InlineData(@"C:\Users\Alice\Desktop", DefenderExclusionRisk.High, DefenderExclusionPolicy.ReasonDesktopFolder)]
    [InlineData(@"C:\Users\Alice\AppData\Local\Temp", DefenderExclusionRisk.High, DefenderExclusionPolicy.ReasonTempFolder)]
    [InlineData(@"%TEMP%", DefenderExclusionRisk.High, DefenderExclusionPolicy.ReasonTempFolder)]
    [InlineData(@"C:\Users\Alice\AppData\Roaming", DefenderExclusionRisk.High, DefenderExclusionPolicy.ReasonAppDataFolder)]
    [InlineData(@"%LOCALAPPDATA%", DefenderExclusionRisk.High, DefenderExclusionPolicy.ReasonAppDataFolder)]
    [InlineData(@"C:\Program Files", DefenderExclusionRisk.High, DefenderExclusionPolicy.ReasonProgramFilesRoot)]
    [InlineData(@"C:\Projects\Build\*\out", DefenderExclusionRisk.Medium, DefenderExclusionPolicy.ReasonBroadWildcardPath)]
    [InlineData(@"C:\Games\ExampleGame\cache", DefenderExclusionRisk.Low, DefenderExclusionPolicy.ReasonSpecific)]
    public void DefenderExclusionPolicy_ClassifiesPathsAccurately(
        string path,
        DefenderExclusionRisk expectedRisk,
        string expectedReason)
    {
        var entry = DefenderExclusionPolicy.Classify(DefenderExclusionKind.Path, path, @"C:\Users\Alice");
        Assert.Equal(expectedRisk, entry.Risk);
        Assert.Contains(expectedReason, entry.ReasonKeys);
    }

    [Theory]
    [InlineData(".exe", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonBroadExecutableExtension)]
    [InlineData("*.dll", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonBroadExecutableExtension)]
    [InlineData("ps1", DefenderExclusionRisk.High, DefenderExclusionPolicy.ReasonBroadScriptExtension)]
    [InlineData(".bat", DefenderExclusionRisk.High, DefenderExclusionPolicy.ReasonBroadScriptExtension)]
    [InlineData(".zip", DefenderExclusionRisk.Medium, DefenderExclusionPolicy.ReasonBroadMacroOrArchiveExtension)]
    [InlineData(".mygamepak", DefenderExclusionRisk.Low, DefenderExclusionPolicy.ReasonSpecific)]
    [InlineData("*", DefenderExclusionRisk.Critical, DefenderExclusionPolicy.ReasonWildcardAll)]
    public void DefenderExclusionPolicy_ClassifiesExtensionsAccurately(
        string ext,
        DefenderExclusionRisk expectedRisk,
        string expectedReason)
    {
        var entry = DefenderExclusionPolicy.Classify(DefenderExclusionKind.Extension, ext);
        Assert.Equal(expectedRisk, entry.Risk);
        Assert.Contains(expectedReason, entry.ReasonKeys);
    }

    [Fact]
    public void DefenderExclusionPolicy_AuditAggregatesAndSortsDeterministically()
    {
        var fixedTime = new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
        var audit = DefenderExclusionPolicy.Audit(
            paths: [@"C:\Games\Safe", @"C:\Users\Alice\Downloads", @"C:\"],
            extensions: [".exe", ".txt"],
            processes: [@"powershell.exe", @"C:\Tools\SafeApp.exe"],
            ipAddresses: ["0.0.0.0/0", "192.168.1.10"],
            readAtUtc: fixedTime,
            userProfile: @"C:\Users\Alice");

        Assert.True(audit.IsAvailable);
        Assert.False(audit.AccessDenied);
        Assert.Equal(9, audit.TotalCount);
        Assert.Equal(4, audit.CriticalCount);
        Assert.Equal(1, audit.HighCount);
        Assert.Equal(0, audit.MediumCount);
        Assert.Equal(4, audit.LowCount);
        Assert.Equal(DefenderExclusionRisk.Critical, audit.Entries[0].Risk);
        Assert.Equal(DefenderExclusionRisk.Low, audit.Entries[^1].Risk);
        Assert.Equal(fixedTime, audit.ReadAtUtc);
    }

    [Fact]
    public void AsrCatalog_ContainsAllSevenVerifiedHomeFriendlyRulesAndModes()
    {
        Assert.Equal(7, AsrCatalog.All.Count);

        var expectedGuids = new[]
        {
            "56a863a9-875e-4185-98a7-b882c64b5ce5",
            "9e6c4e1f-7d60-472f-ba1a-a39ef669e4b2",
            "be9ba2d9-53ea-4cdc-84e5-9b1eeee46550",
            "5beb7efe-fd9a-4556-801d-275e5ffc04cc",
            "d3e037e1-3eb8-44c8-a917-57927947596d",
            "b2b3f03d-00a1-49fc-bada-678cf7feccf7",
            "92e97fa1-2edf-4476-bdd6-9dd0b4dddc7b",
        };

        Assert.Equal(expectedGuids, AsrCatalog.All.Select(r => r.Guid).ToArray());
        Assert.Equal(7, AsrCatalog.All.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(AsrCatalog.All, rule =>
        {
            Assert.True(AsrCatalog.TryNormalizeGuid(rule.Guid.ToUpperInvariant(), out var norm));
            Assert.Equal(rule.Guid, norm);
            Assert.StartsWith("https://learn.microsoft.com/", rule.DocsUrl, StringComparison.Ordinal);
            Assert.True(AsrCatalog.IsValidActionMode(rule.RecommendedConservative));
            Assert.True(AsrCatalog.IsValidActionMode(rule.RecommendedBalanced));
            Assert.True(AsrCatalog.IsValidActionMode(rule.RecommendedStrict));
        });

        Assert.Equal(AsrRuleMode.Disabled, AsrCatalog.ParseMode(0));
        Assert.Equal(AsrRuleMode.Block, AsrCatalog.ParseMode(1));
        Assert.Equal(AsrRuleMode.Audit, AsrCatalog.ParseMode(2));
        Assert.Equal(AsrRuleMode.Warn, AsrCatalog.ParseMode(6));
        Assert.Equal(AsrRuleMode.Unknown, AsrCatalog.ParseMode(99));
        Assert.Equal(6, AsrCatalog.ToRawAction(AsrRuleMode.Warn));
        Assert.Throws<ArgumentOutOfRangeException>(() => AsrCatalog.ToRawAction(AsrRuleMode.Unknown));

        // Reject injection or non-canonical GUID strings.
        Assert.False(AsrCatalog.TryNormalizeGuid("56a863a9-875e-4185-98a7-b882c64b5ce5; calc", out _));
        Assert.False(AsrCatalog.TryNormalizeGuid("{56a863a9-875e-4185-98a7-b882c64b5ce5}", out _));
        Assert.False(AsrCatalog.TryNormalizeGuid("56a863a9875e418598a7b882c64b5ce5", out _));
    }

    [Fact]
    public void CfaPolicy_ValidatesFoldersAndAllowedAppsStrictly()
    {
        Assert.Equal(CfaMode.Disabled, CfaPolicy.ParseMode(0));
        Assert.Equal(CfaMode.Enabled, CfaPolicy.ParseMode(1));
        Assert.Equal(CfaMode.AuditMode, CfaPolicy.ParseMode(2));
        Assert.Equal(CfaMode.Unknown, CfaPolicy.ParseMode(4));

        var okFolder = CfaPolicy.ValidateProtectedFolder(@"D:\Vault\Photos\");
        Assert.True(okFolder.IsValid);
        Assert.Equal(@"D:\Vault\Photos", okFolder.Normalized);
        Assert.Null(okFolder.ErrorKey);

        Assert.Equal(CfaPolicy.ErrorDriveRootNotAllowed, CfaPolicy.ValidateProtectedFolder(@"C:\").ErrorKey);
        Assert.Equal(CfaPolicy.ErrorSystemRootNotAllowed, CfaPolicy.ValidateProtectedFolder(@"C:\Windows\System32").ErrorKey);
        Assert.Equal(CfaPolicy.ErrorUncNotAllowed, CfaPolicy.ValidateProtectedFolder(@"\\server\share\docs").ErrorKey);
        Assert.Equal(CfaPolicy.ErrorWildcardNotAllowed, CfaPolicy.ValidateProtectedFolder(@"D:\Docs\*").ErrorKey);
        Assert.Equal(CfaPolicy.ErrorInvalidPath, CfaPolicy.ValidateProtectedFolder("relative\\folder").ErrorKey);
        Assert.Equal(CfaPolicy.ErrorInvalidPath, CfaPolicy.ValidateProtectedFolder("D:\\Docs\nEvil").ErrorKey);

        var okApp = CfaPolicy.ValidateAllowedApp(@"C:\Program Files\MyEditor\editor.exe");
        Assert.True(okApp.IsValid);
        Assert.False(okApp.IsBroadOrLolBin);
        Assert.Null(okApp.WarningKey);

        var lolBin = CfaPolicy.ValidateAllowedApp(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe");
        Assert.True(lolBin.IsValid);
        Assert.True(lolBin.IsBroadOrLolBin);
        Assert.Equal(CfaPolicy.WarningBroadLolBin, lolBin.WarningKey);

        Assert.Equal(CfaPolicy.ErrorNotExecutable, CfaPolicy.ValidateAllowedApp(@"C:\Tools\script.ps1").WarningKey);
        Assert.Equal(CfaPolicy.ErrorUncNotAllowed, CfaPolicy.ValidateAllowedApp(@"\\server\share\app.exe").WarningKey);

        var status = CfaPolicy.BuildStatus(
            CfaMode.AuditMode,
            [@"C:\Users\Alice\Documents", @"C:\"],
            [@"C:\Program Files\App\app.exe", @"C:\Windows\System32\cmd.exe"]);
        Assert.Equal(CfaMode.AuditMode, status.Mode);
        Assert.True(status.ProtectedFolders[0].IsDefaultFolder);
        Assert.False(status.ProtectedFolders[1].IsValid);
        Assert.True(status.AllowedApplications[1].IsSystemOrBroad);
    }

    [Fact]
    public void ExtendedHardeningCatalog_MatchesAllFiveRequiredIdsAndValues()
    {
        var expected = new[]
        {
            ExtendedHardeningCatalog.PrivacyAdvertisingId,
            ExtendedHardeningCatalog.PrivacyClipboardCloud,
            ExtendedHardeningCatalog.SystemRemoteAssistance,
            ExtendedHardeningCatalog.NetworkLlmnr,
            ExtendedHardeningCatalog.NetworkSmbv1,
        };

        Assert.Equal(expected, ExtendedHardeningCatalog.All.Select(d => d.Id).ToArray());
        Assert.Equal(5, ExtendedHardeningCatalog.AllDefinitions.Count);
        Assert.Equal(HardeningScope.CurrentUser, ExtendedHardeningCatalog.Find(ExtendedHardeningCatalog.PrivacyAdvertisingId)?.Scope);
        Assert.Equal(HardeningScope.Machine, ExtendedHardeningCatalog.Find(ExtendedHardeningCatalog.NetworkLlmnr)?.Scope);
        Assert.Equal(0, ExtendedHardeningCatalog.TargetDwordFor(ExtendedHardeningCatalog.NetworkSmbv1));
        Assert.True(ExtendedHardeningCatalog.IsHardenedRawValue(ExtendedHardeningCatalog.NetworkSmbv1, hadValue: false, rawValue: null));
        Assert.False(ExtendedHardeningCatalog.IsHardenedRawValue(ExtendedHardeningCatalog.NetworkSmbv1, hadValue: true, rawValue: 1));
        Assert.False(ExtendedHardeningCatalog.IsHardenedRawValue(ExtendedHardeningCatalog.PrivacyAdvertisingId, hadValue: false, rawValue: null));
        Assert.True(ExtendedHardeningCatalog.IsHardenedRawValue(ExtendedHardeningCatalog.PrivacyAdvertisingId, hadValue: true, rawValue: 0));
    }

    [Fact]
    public void SecurityPresetPlanner_ComputesDeterministicNonMutatingDiffs()
    {
        var allDisabled = AsrCatalog.All
            .Select(r => new AsrRuleStatus(r, AsrRuleMode.Disabled, IsConfigured: false))
            .ToList();
        var cfaOff = CfaPolicy.BuildStatus(CfaMode.Disabled, [], []);
        var hardeningStates = new Dictionary<string, bool?>
        {
            [ExtendedHardeningCatalog.PrivacyAdvertisingId] = false,
            [ExtendedHardeningCatalog.PrivacyClipboardCloud] = false,
            [ExtendedHardeningCatalog.SystemRemoteAssistance] = false,
            [ExtendedHardeningCatalog.NetworkLlmnr] = null, // unknown -> skipped
            [ExtendedHardeningCatalog.NetworkSmbv1] = true, // already hardened
        };

        var snapshot = new SecurityPresetSnapshot(allDisabled, cfaOff, hardeningStates);

        var conservative = SecurityPresetPlanner.ComputeDiff(SecurityPresetLevel.Conservative, snapshot);
        var balanced = SecurityPresetPlanner.ComputeDiff(SecurityPresetLevel.Balanced, snapshot);
        var strict = SecurityPresetPlanner.ComputeDiff(SecurityPresetLevel.Strict, snapshot);

        Assert.True(conservative.Changes.Count < balanced.Changes.Count);
        Assert.Equal(balanced.Changes.Count, strict.Changes.Count);
        Assert.True(
            balanced.Changes.Count(c => c.Kind == SecurityChangeKind.AsrRule && c.DesiredValue == nameof(AsrRuleMode.Block))
            < strict.Changes.Count(c => c.Kind == SecurityChangeKind.AsrRule && c.DesiredValue == nameof(AsrRuleMode.Block)));
        Assert.All(
            strict.Changes.Where(c => c.Kind == SecurityChangeKind.AsrRule),
            c => Assert.Equal(nameof(AsrRuleMode.Block), c.DesiredValue));
        Assert.Contains(ExtendedHardeningCatalog.NetworkLlmnr, strict.SkippedIds);
        Assert.DoesNotContain(strict.Changes, c => c.TargetId == ExtendedHardeningCatalog.NetworkSmbv1);
        Assert.Equal("AuditMode", balanced.Changes.Single(c => c.Kind == SecurityChangeKind.ControlledFolderAccess).DesiredValue);
        Assert.Equal("Enabled", strict.Changes.Single(c => c.Kind == SecurityChangeKind.ControlledFolderAccess).DesiredValue);

        // Deterministic repeated run yields identical ordering.
        var strictAgain = SecurityPresetPlanner.ComputeDiff(SecurityPresetLevel.Strict, snapshot);
        Assert.Equal(strict.Changes, strictAgain.Changes);
        Assert.Equal(strict.SkippedIds, strictAgain.SkippedIds);

        // Already-aligned Balanced snapshot produces empty diff.
        var alignedAsr = AsrCatalog.All
            .Select(r => new AsrRuleStatus(r, r.RecommendedBalanced, IsConfigured: true))
            .ToList();
        var alignedHardening = ExtendedHardeningCatalog.All.ToDictionary(d => d.Id, _ => (bool?)true);
        var alignedDiff = SecurityPresetPlanner.ComputeDiff(
            SecurityPresetLevel.Balanced,
            new SecurityPresetSnapshot(alignedAsr, CfaPolicy.BuildStatus(CfaMode.AuditMode, [], []), alignedHardening));
        Assert.False(alignedDiff.HasChanges);
        Assert.Empty(alignedDiff.SkippedIds);
    }

    [Fact]
    public void DefenderAdvancedReader_ParsersHandleWmiShapesSafely()
    {
        var now = new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
        var prefRow = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["ExclusionPath"] = new[] { @"C:\Users\Alice\Downloads", @"D:\Builds\Safe" },
            ["ExclusionExtension"] = new[] { ".exe" },
            ["ExclusionProcess"] = null,
            ["ExclusionIpAddress"] = new[] { "10.0.0.1" },
            ["AttackSurfaceReductionRules_Ids"] = new[] { AsrCatalog.EmailExecutableContentGuid.ToUpperInvariant(), "bad-guid" },
            ["AttackSurfaceReductionRules_Actions"] = new byte[] { 1, 2 },
            ["EnableControlledFolderAccess"] = (uint)2,
            ["ControlledFolderAccessProtectedFolders"] = new[] { @"C:\Users\Alice\Documents" },
            ["ControlledFolderAccessAllowedApplications"] = new[] { @"C:\Tools\backup.exe" },
        };

        var exclusions = DefenderAdvancedReader.ParseExclusions(prefRow, now, @"C:\Users\Alice");
        Assert.Equal(4, exclusions.TotalCount);
        Assert.Equal(1, exclusions.CriticalCount);
        Assert.Equal(1, exclusions.HighCount);

        var asr = DefenderAdvancedReader.ParseAsrRules(prefRow);
        Assert.Equal(7, asr.Count);
        var emailRule = asr.Single(r => r.Rule.Guid == AsrCatalog.EmailExecutableContentGuid);
        Assert.True(emailRule.IsConfigured);
        Assert.Equal(AsrRuleMode.Block, emailRule.Mode);
        Assert.False(asr.Single(r => r.Rule.Guid == AsrCatalog.UsbUntrustedProcessesGuid).IsConfigured);

        var cfa = DefenderAdvancedReader.ParseCfaStatus(prefRow, now);
        Assert.True(cfa.IsAvailable);
        Assert.Equal(CfaMode.AuditMode, cfa.Mode);
        Assert.Single(cfa.ProtectedFolders);
        Assert.Single(cfa.AllowedApplications);

        var dg = DefenderAdvancedReader.ParseDeviceGuard(new Dictionary<string, object?>
        {
            ["VirtualizationBasedSecurityStatus"] = (uint)2,
            ["SecurityServicesConfigured"] = new uint[] { 1, 2 },
            ["SecurityServicesRunning"] = new uint[] { 2 },
        });
        Assert.Equal(VbsStatus.Running, dg.VbsStatus);
        Assert.True(dg.HvciConfigured);
        Assert.True(dg.HvciRunning);
        Assert.True(dg.CredentialGuardConfigured);
        Assert.False(dg.CredentialGuardRunning);

        var bl = DefenderAdvancedReader.ParseBitLocker(
        [
            new Dictionary<string, object?>
            {
                ["DriveLetter"] = "C:",
                ["ProtectionStatus"] = (uint)1,
                ["ConversionStatus"] = (uint)1,
                ["EncryptionMethod"] = (uint)6,
                ["PersistentVolumeID"] = "{VOL-1}",
            },
        ]);
        Assert.True(bl.IsAvailable);
        Assert.Single(bl.Volumes);
        Assert.Equal(BitLockerProtectionState.On, bl.Volumes[0].ProtectionStatus);
        Assert.Equal(BitLockerConversionState.FullyEncrypted, bl.Volumes[0].ConversionStatus);
        Assert.Equal(6, bl.Volumes[0].EncryptionMethod);
    }

    [Fact]
    public async Task DefenderPolicyManager_WritesAtomicBackupBeforeWrite_AndRollsBackCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupDir = Path.Combine(_tempDir.FullName, "backups");
        var executor = new FakePolicyExecutor();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero));
        var manager = new DefenderPolicyManager(backupDir, executor, clock);

        bool backupExistedDuringWrite = false;
        executor.OnBeforeWrite = () =>
        {
            backupExistedDuringWrite = Directory.Exists(backupDir)
                && Directory.EnumerateFiles(backupDir, "*.json").Any();
        };

        // Case 1: unconfigured ASR rule -> Block -> rollback removes rule
        var apply = await manager.SetAsrRuleModeAsync(AsrCatalog.EmailExecutableContentGuid, AsrRuleMode.Block, ct);
        Assert.Equal(DefenderPolicyChangeStatus.Applied, apply.Status);
        Assert.True(backupExistedDuringWrite);
        Assert.NotNull(apply.BackupPath);
        Assert.True(File.Exists(apply.BackupPath));

        // Same state does not create another backup or call executor write.
        var writesBefore = executor.WriteCount;
        var noop = await manager.SetAsrRuleModeAsync(AsrCatalog.EmailExecutableContentGuid, AsrRuleMode.Block, ct);
        Assert.Equal(DefenderPolicyChangeStatus.AlreadyInState, noop.Status);
        Assert.Equal(writesBefore, executor.WriteCount);

        var rollback = await manager.RollbackFromBackupAsync(apply.BackupPath!, ct);
        Assert.Equal(DefenderPolicyChangeStatus.Restored, rollback.Status);
        Assert.False(executor.AsrRules.ContainsKey(AsrCatalog.EmailExecutableContentGuid));

        // Case 2: configured ASR rule (Audit -> Block -> rollback to Audit)
        executor.AsrRules[AsrCatalog.LsassCredentialTheftGuid] = AsrRuleMode.Audit;
        var apply2 = await manager.SetAsrRuleModeAsync(AsrCatalog.LsassCredentialTheftGuid, AsrRuleMode.Block, ct);
        Assert.Equal(DefenderPolicyChangeStatus.Applied, apply2.Status);
        Assert.Equal(AsrRuleMode.Block, executor.AsrRules[AsrCatalog.LsassCredentialTheftGuid]);

        var rollback2 = await manager.RollbackFromBackupAsync(apply2.BackupPath!, ct);
        Assert.Equal(DefenderPolicyChangeStatus.Restored, rollback2.Status);
        Assert.Equal(AsrRuleMode.Audit, executor.AsrRules[AsrCatalog.LsassCredentialTheftGuid]);

        // Case 3: CFA mode change and rollback
        executor.CfaMode = CfaMode.Disabled;
        var cfaApply = await manager.SetCfaModeAsync(CfaMode.AuditMode, ct);
        Assert.Equal(DefenderPolicyChangeStatus.Applied, cfaApply.Status);
        Assert.Equal(CfaMode.AuditMode, executor.CfaMode);

        var cfaRollback = await manager.RollbackFromBackupAsync(cfaApply.BackupPath!, ct);
        Assert.Equal(DefenderPolicyChangeStatus.Restored, cfaRollback.Status);
        Assert.Equal(CfaMode.Disabled, executor.CfaMode);

        // Case 4: remove exclusion and rollback re-adds it
        executor.PathExclusions.Add(@"C:\Users\Alice\Downloads");
        var exclRemove = await manager.RemoveExclusionAsync(DefenderExclusionKind.Path, @"C:\Users\Alice\Downloads", ct);
        Assert.Equal(DefenderPolicyChangeStatus.Applied, exclRemove.Status);
        Assert.Empty(executor.PathExclusions);

        var exclRollback = await manager.RollbackFromBackupAsync(exclRemove.BackupPath!, ct);
        Assert.Equal(DefenderPolicyChangeStatus.Restored, exclRollback.Status);
        Assert.Contains(@"C:\Users\Alice\Downloads", executor.PathExclusions);
    }

    [Fact]
    public async Task DefenderPolicyManager_DetectsReadBackMismatch_AndPropagatesErrors()
    {
        var ct = TestContext.Current.CancellationToken;
        var backupDir = Path.Combine(_tempDir.FullName, "mismatch-backups");
        var executor = new FakePolicyExecutor { SimulateSilentMismatch = true };
        var manager = new DefenderPolicyManager(backupDir, executor);

        var res = await manager.SetAsrRuleModeAsync(AsrCatalog.ObfuscatedScriptsGuid, AsrRuleMode.Block, ct);
        Assert.Equal(DefenderPolicyChangeStatus.VerifyFailed, res.Status);
        Assert.Equal("Block", res.ExpectedValue);
        Assert.Equal("Audit", res.ObservedValue);
        Assert.NotNull(res.BackupPath);
        Assert.True(File.Exists(res.BackupPath));

        // Explicit AccessDenied propagation
        executor.SimulateSilentMismatch = false;
        executor.ForcedWriteFailure = DefenderPolicyChangeStatus.AccessDenied;
        var denied = await manager.SetCfaModeAsync(CfaMode.Enabled, ct);
        Assert.Equal(DefenderPolicyChangeStatus.AccessDenied, denied.Status);

        // Explicit TamperProtected propagation
        executor.ForcedWriteFailure = DefenderPolicyChangeStatus.TamperProtected;
        var tampered = await manager.SetCfaModeAsync(CfaMode.Enabled, ct);
        Assert.Equal(DefenderPolicyChangeStatus.TamperProtected, tampered.Status);

        // Invalid input never invokes executor
        var writesBefore = executor.WriteCount;
        var badGuid = await manager.SetAsrRuleModeAsync("not-a-guid; rm -rf /", AsrRuleMode.Block, ct);
        var badMode = await manager.SetAsrRuleModeAsync(AsrCatalog.EmailExecutableContentGuid, AsrRuleMode.Unknown, ct);
        var badFolder = await manager.AddCfaProtectedFolderAsync(@"C:\", ct);
        Assert.Equal(DefenderPolicyChangeStatus.InvalidInput, badGuid.Status);
        Assert.Equal(DefenderPolicyChangeStatus.InvalidInput, badMode.Status);
        Assert.Equal(DefenderPolicyChangeStatus.InvalidInput, badFolder.Status);
        Assert.Equal(writesBefore, executor.WriteCount);

        // Unsupported backup schema returns InvalidInput
        var badBackup = Path.Combine(_tempDir.FullName, "bad-backup.json");
        var badRecord = new DefenderPolicyBackupRecord("99", DefenderPolicyManager.KindAsrRule, AsrCatalog.EmailExecutableContentGuid, false, null, DateTimeOffset.UtcNow);
        await File.WriteAllTextAsync(
            badBackup,
            JsonSerializer.Serialize(badRecord, new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } }),
            ct);
        var badRollback = await manager.RollbackFromBackupAsync(badBackup, ct);
        Assert.Equal(DefenderPolicyChangeStatus.InvalidInput, badRollback.Status);
    }

    [Fact]
    public async Task DefenderPolicyManager_AbortsWriteWhenBackupFails()
    {
        var ct = TestContext.Current.CancellationToken;
        // Point backup directory at an existing regular file so Directory.CreateDirectory fails.
        var fileAsDir = Path.Combine(_tempDir.FullName, "not-a-dir");
        await File.WriteAllTextAsync(fileAsDir, "blocker", ct);

        var executor = new FakePolicyExecutor();
        var manager = new DefenderPolicyManager(fileAsDir, executor);

        var result = await manager.SetAsrRuleModeAsync(AsrCatalog.EmailExecutableContentGuid, AsrRuleMode.Block, ct);
        Assert.Equal(DefenderPolicyChangeStatus.BackupFailed, result.Status);
        Assert.Equal(0, executor.WriteCount);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakePolicyExecutor : IDefenderPolicyExecutor
    {
        public Dictionary<string, AsrRuleMode> AsrRules { get; } = new(StringComparer.OrdinalIgnoreCase);
        public CfaMode CfaMode { get; set; } = CfaMode.Disabled;
        public List<string> ProtectedFolders { get; } = [];
        public List<string> AllowedApps { get; } = [];
        public List<string> PathExclusions { get; } = [];
        public List<string> ExtensionExclusions { get; } = [];
        public List<string> ProcessExclusions { get; } = [];
        public List<string> IpExclusions { get; } = [];

        public bool SimulateSilentMismatch { get; set; }
        public DefenderPolicyChangeStatus? ForcedWriteFailure { get; set; }
        public Action? OnBeforeWrite { get; set; }
        public int WriteCount { get; private set; }

        public Task<PolicyReadResult<(bool Configured, AsrRuleMode Mode)>> ReadAsrRuleAsync(string normalizedGuid, CancellationToken cancel) =>
            Task.FromResult(AsrRules.TryGetValue(normalizedGuid, out var mode)
                ? new PolicyReadResult<(bool, AsrRuleMode)>(true, DefenderPolicyChangeStatus.Applied, (true, mode))
                : new PolicyReadResult<(bool, AsrRuleMode)>(true, DefenderPolicyChangeStatus.Applied, (false, AsrRuleMode.Disabled)));

        public Task<PolicyExecResult> SetAsrRuleAsync(string normalizedGuid, AsrRuleMode mode, CancellationToken cancel)
        {
            OnBeforeWrite?.Invoke();
            WriteCount++;
            if (ForcedWriteFailure is { } fail)
            {
                return Task.FromResult(new PolicyExecResult(false, fail, fail.ToString()));
            }

            AsrRules[normalizedGuid] = SimulateSilentMismatch ? AsrRuleMode.Audit : mode;
            return Task.FromResult(new PolicyExecResult(true, DefenderPolicyChangeStatus.Applied));
        }

        public Task<PolicyExecResult> RemoveAsrRuleAsync(string normalizedGuid, CancellationToken cancel)
        {
            OnBeforeWrite?.Invoke();
            WriteCount++;
            if (ForcedWriteFailure is { } fail)
            {
                return Task.FromResult(new PolicyExecResult(false, fail, fail.ToString()));
            }

            AsrRules.Remove(normalizedGuid);
            return Task.FromResult(new PolicyExecResult(true, DefenderPolicyChangeStatus.Applied));
        }

        public Task<PolicyReadResult<CfaMode>> ReadCfaModeAsync(CancellationToken cancel) =>
            Task.FromResult(new PolicyReadResult<CfaMode>(true, DefenderPolicyChangeStatus.Applied, CfaMode));

        public Task<PolicyExecResult> SetCfaModeAsync(CfaMode mode, CancellationToken cancel)
        {
            OnBeforeWrite?.Invoke();
            WriteCount++;
            if (ForcedWriteFailure is { } fail)
            {
                return Task.FromResult(new PolicyExecResult(false, fail, fail.ToString()));
            }

            CfaMode = SimulateSilentMismatch ? CfaMode.Disabled : mode;
            return Task.FromResult(new PolicyExecResult(true, DefenderPolicyChangeStatus.Applied));
        }

        public Task<PolicyReadResult<IReadOnlyList<string>>> ReadCfaProtectedFoldersAsync(CancellationToken cancel) =>
            Task.FromResult(new PolicyReadResult<IReadOnlyList<string>>(true, DefenderPolicyChangeStatus.Applied, ProtectedFolders.ToList()));

        public Task<PolicyExecResult> AddCfaProtectedFolderAsync(string folderPath, CancellationToken cancel) =>
            MutateList(ProtectedFolders, folderPath, add: true);

        public Task<PolicyExecResult> RemoveCfaProtectedFolderAsync(string folderPath, CancellationToken cancel) =>
            MutateList(ProtectedFolders, folderPath, add: false);

        public Task<PolicyReadResult<IReadOnlyList<string>>> ReadCfaAllowedAppsAsync(CancellationToken cancel) =>
            Task.FromResult(new PolicyReadResult<IReadOnlyList<string>>(true, DefenderPolicyChangeStatus.Applied, AllowedApps.ToList()));

        public Task<PolicyExecResult> AddCfaAllowedAppAsync(string executablePath, CancellationToken cancel) =>
            MutateList(AllowedApps, executablePath, add: true);

        public Task<PolicyExecResult> RemoveCfaAllowedAppAsync(string executablePath, CancellationToken cancel) =>
            MutateList(AllowedApps, executablePath, add: false);

        public Task<PolicyReadResult<IReadOnlyList<string>>> ReadExclusionsAsync(DefenderExclusionKind kind, CancellationToken cancel) =>
            Task.FromResult(new PolicyReadResult<IReadOnlyList<string>>(true, DefenderPolicyChangeStatus.Applied, ListFor(kind).ToList()));

        public Task<PolicyExecResult> AddExclusionAsync(DefenderExclusionKind kind, string value, CancellationToken cancel) =>
            MutateList(ListFor(kind), value, add: true);

        public Task<PolicyExecResult> RemoveExclusionAsync(DefenderExclusionKind kind, string value, CancellationToken cancel) =>
            MutateList(ListFor(kind), value, add: false);

        private List<string> ListFor(DefenderExclusionKind kind) => kind switch
        {
            DefenderExclusionKind.Path => PathExclusions,
            DefenderExclusionKind.Extension => ExtensionExclusions,
            DefenderExclusionKind.Process => ProcessExclusions,
            DefenderExclusionKind.IpAddress => IpExclusions,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };

        private Task<PolicyExecResult> MutateList(List<string> list, string value, bool add)
        {
            OnBeforeWrite?.Invoke();
            WriteCount++;
            if (ForcedWriteFailure is { } fail)
            {
                return Task.FromResult(new PolicyExecResult(false, fail, fail.ToString()));
            }

            if (SimulateSilentMismatch)
            {
                return Task.FromResult(new PolicyExecResult(true, DefenderPolicyChangeStatus.Applied));
            }

            if (add)
            {
                if (!list.Contains(value, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(value);
                }
            }
            else
            {
                list.RemoveAll(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase));
            }

            return Task.FromResult(new PolicyExecResult(true, DefenderPolicyChangeStatus.Applied));
        }
    }
}
