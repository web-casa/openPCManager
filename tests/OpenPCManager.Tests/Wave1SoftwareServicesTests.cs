using OpenPCManager.Core.Services;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave1SoftwareServicesTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("openpcmanager-wave1-w3-");

    public void Dispose() => _tempDir.Delete(recursive: true);

    [Theory]
    [InlineData("Microsoft.VisualStudioCode")]
    [InlineData("7zip.7zip")]
    [InlineData("Git.Git")]
    [InlineData("Python.Python.3.12")]
    [InlineData("OpenJS.NodeJS.LTS")]
    [InlineData("Notepad++.Notepad++")]
    [InlineData("foo-bar.baz_1")]
    [InlineData("XP9KHM4BK9FZ7Q")]
    public void WinGetPolicy_IsValidPackageId_AcceptsStandardIds(string id)
    {
        Assert.True(WinGetPolicy.IsValidPackageId(id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-accept-package-agreements")]
    [InlineData("--all")]
    [InlineData(".hidden")]
    [InlineData("trailing.")]
    [InlineData("Git.Git..Evil")]
    [InlineData("Git.Git;calc")]
    [InlineData("Git.Git|cmd")]
    [InlineData("Git.Git&whoami")]
    [InlineData("Git.Git>out.txt")]
    [InlineData("Git.Git<in.txt")]
    [InlineData("Git.Git^x")]
    [InlineData("%COMSPEC%")]
    [InlineData("$env:PATH")]
    [InlineData("!var!")]
    [InlineData("(Git.Git)")]
    [InlineData("[Git.Git]")]
    [InlineData("{Git.Git}")]
    [InlineData("\"Git.Git\"")]
    [InlineData("'Git.Git'")]
    [InlineData("Git/Git")]
    [InlineData("Git\\Git")]
    [InlineData("Git.Git`id`")]
    [InlineData("Git.Git --force")]
    [InlineData("Git.Git\n--all")]
    [InlineData("Git.Git\0")]
    public void WinGetPolicy_IsValidPackageId_RejectsInvalidAndInjectionPayloads(string? id)
    {
        Assert.False(WinGetPolicy.IsValidPackageId(id));
    }

    [Fact]
    public void WinGetPolicy_IsValidPackageId_RejectsOverlongId()
    {
        Assert.False(WinGetPolicy.IsValidPackageId(new string('a', WinGetPolicy.MaxPackageIdLength + 1)));
        Assert.True(WinGetPolicy.IsValidPackageId(new string('a', WinGetPolicy.MaxPackageIdLength)));
    }

    [Fact]
    public void WinGetPolicy_BuildUpgradeArgs_BuildsArgumentArrayAndRejectsBadId()
    {
        var defaultArgs = WinGetPolicy.BuildUpgradeArgs("Git.Git");
        Assert.Equal(
            ["upgrade", "--id", "Git.Git", "--exact", "--disable-interactivity"],
            defaultArgs);

        var explicitArgs = WinGetPolicy.BuildUpgradeArgs("Git.Git", acceptPackageAgreements: true, acceptSourceAgreements: true);
        Assert.Equal(
            ["upgrade", "--id", "Git.Git", "--exact", "--disable-interactivity", "--accept-source-agreements", "--accept-package-agreements"],
            explicitArgs);

        var checkArgs = WinGetPolicy.BuildCheckUpgradesArgs();
        Assert.Equal(["upgrade", "--accept-source-agreements", "--disable-interactivity"], checkArgs);

        Assert.Throws<ArgumentException>(() => WinGetPolicy.BuildUpgradeArgs("Git.Git;calc"));
        Assert.Throws<ArgumentException>(() => WinGetPolicy.BuildUpgradeArgs("--all"));
    }

    [Fact]
    public async Task WinGetManager_UpgradePackageAsync_RejectsInvalidIdWithoutExecuting()
    {
        var fakeExe = Path.Combine(_tempDir.FullName, "nonexistent-winget.exe");
        var mgr = new WinGetManager(executablePathOverride: fakeExe);

        var result = await mgr.UpgradePackageAsync("Git.Git & calc", TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
        Assert.Contains("Invalid", result.Detail, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(WinGetAvailabilityStatus.NotInstalled, mgr.GetAvailability().Status);
    }

    [Fact]
    public void WinGetManager_ParseUpgradeTable_ParsesEnglishWithSpinnerAndFooter()
    {
        const string stdout =
            "   - \r   \\ \r   | \r   \r" +
            "Name                         Id                           Version     Available   Source\r\n" +
            "----------------------------------------------------------------------------------------\r\n" +
            "Git                          Git.Git                      2.44.0      2.45.2      winget\r\n" +
            "7-Zip 23.01 (x64)            7zip.7zip                    23.01       24.07       winget\r\n" +
            "Visual Studio Code           Microsoft.VisualStudioCode   Unknown     1.91.1      winget\r\n" +
            "3 upgrades available.\r\n";

        var items = WinGetManager.ParseUpgradeTable(stdout);
        Assert.Equal(3, items.Count);
        Assert.Equal(new WinGetUpgradeItem("Git", "Git.Git", "2.44.0", "2.45.2", "winget"), items[0]);
        Assert.Equal(new WinGetUpgradeItem("7-Zip 23.01 (x64)", "7zip.7zip", "23.01", "24.07", "winget"), items[1]);
        Assert.Equal(new WinGetUpgradeItem("Visual Studio Code", "Microsoft.VisualStudioCode", "Unknown", "1.91.1", "winget"), items[2]);
    }

    [Fact]
    public void WinGetManager_ParseUpgradeTable_ParsesFourColumnsAndCjkNames()
    {
        const string stdout =
            "名称               ID               版本      可用\n" +
            "----------------------------------------------------\n" +
            "微信               Tencent.WeChat   3.9.10    3.9.11\n" +
            "2 个升级可用。\n";

        var items = WinGetManager.ParseUpgradeTable(stdout);
        Assert.Single(items);
        Assert.Equal("微信", items[0].Name);
        Assert.Equal("Tencent.WeChat", items[0].Id);
        Assert.Equal("3.9.10", items[0].InstalledVersion);
        Assert.Equal("3.9.11", items[0].AvailableVersion);
        Assert.Equal("", items[0].Source);
    }

    [Fact]
    public void WinGetManager_ParseUpgradeTable_SkipsInvalidIdsAndEmptyOutput()
    {
        Assert.Empty(WinGetManager.ParseUpgradeTable(""));
        Assert.Empty(WinGetManager.ParseUpgradeTable("No installed package found matching input criteria."));

        const string stdout =
            "Name        Id                  Version   Available   Source\n" +
            "------------------------------------------------------------\n" +
            "BadEntry    Bad;Id              1.0       2.0         winget\n" +
            "Truncated   Vendor.LongName…    1.0       2.0         winget\n" +
            "GoodApp     Vendor.GoodApp      1.0       2.0         winget\n";

        var items = WinGetManager.ParseUpgradeTable(stdout);
        Assert.Single(items);
        Assert.Equal("Vendor.GoodApp", items[0].Id);
    }

    [Fact]
    public void ZombieUninstallerDetector_FlagsMissingFilesAndFolders_ReadOnly()
    {
        var realDir = Path.Combine(_tempDir.FullName, "RealApp");
        Directory.CreateDirectory(realDir);
        var realExe = Path.Combine(realDir, "uninstall.exe");
        File.WriteAllText(realExe, "stub");

        var missingDir = Path.Combine(_tempDir.FullName, "GoneApp");
        var missingExe = Path.Combine(missingDir, "uninstall.exe");
        var systemDir = Path.Combine(_tempDir.FullName, "System32");

        var entries = new List<InstalledSoftware>
        {
            MakeDesktop("HealthyApp", realDir, $"\"{realExe}\" /S", AppRegistryScope.LocalMachine64, "HealthyKey"),
            MakeDesktop("MissingBoth", missingDir, $"\"{missingExe}\"", AppRegistryScope.CurrentUser, "MissingBothKey"),
            MakeDesktop("MissingDirOnly", missingDir, $"\"{realExe}\"", AppRegistryScope.LocalMachine32, "MissingDirKey"),
            MakeDesktop("ShellHostCmd", realDir, "cmd.exe /c del app", AppRegistryScope.LocalMachine64, "ShellKey"),
            MakeDesktop("MsiHealthy", realDir, "msiexec.exe /X{11111111-2222-3333-4444-555555555555}", AppRegistryScope.LocalMachine64, "MsiKey"),
            MakeDesktop("ProtectedMissing", missingDir, $"\"{missingExe}\"", AppRegistryScope.LocalMachine64, "ProtKey", isProtected: true),
            new(
                UninstallPolicy.MakeId(AppRegistryScope.StoreCurrentUser, "Vendor.StoreApp_1.0_x64__abc"),
                "StoreApp", "Vendor", "1.0", AppInstallKind.Store, AppRegistryScope.StoreCurrentUser,
                0, null, null, null, "Vendor.StoreApp_1.0_x64__abc", false, "Vendor.StoreApp_1.0_x64__abc"),
        };

        var detector = new ZombieUninstallerDetector(
            systemDirectory: systemDir,
            signatureChecker: _ => AuthenticodeStatus.Valid);

        var found = detector.Detect(entries, checkSignatures: false, TestContext.Current.CancellationToken);

        Assert.Equal(3, found.Count);

        var missingBoth = Assert.Single(found, f => f.DisplayName == "MissingBoth");
        Assert.True(missingBoth.Reason.HasFlag(ZombieReason.MissingUninstaller));
        Assert.True(missingBoth.Reason.HasFlag(ZombieReason.MissingInstallLocation));
        Assert.Equal(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\MissingBothKey", missingBoth.RegistryKeyPath);
        Assert.Equal(AuthenticodeStatus.NotChecked, missingBoth.SignatureStatus);

        var missingDirOnly = Assert.Single(found, f => f.DisplayName == "MissingDirOnly");
        Assert.Equal(ZombieReason.MissingInstallLocation, missingDirOnly.Reason);
        Assert.Equal(@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\MissingDirKey", missingDirOnly.RegistryKeyPath);

        var shellCmd = Assert.Single(found, f => f.DisplayName == "ShellHostCmd");
        Assert.Equal(ZombieReason.InvalidUninstallCommand, shellCmd.Reason);
        Assert.Equal(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ShellKey", shellCmd.RegistryKeyPath);

        // Read-only guarantee: existing files/dirs untouched.
        Assert.True(Directory.Exists(realDir));
        Assert.True(File.Exists(realExe));
    }

    [Fact]
    public void ZombieUninstallerDetector_CheckSignatures_FlagsUnsignedAndUntrusted()
    {
        var dir = Path.Combine(_tempDir.FullName, "SigApp");
        Directory.CreateDirectory(dir);
        var unsignedExe = Path.Combine(dir, "unsigned.exe");
        var untrustedExe = Path.Combine(dir, "untrusted.exe");
        var signedExe = Path.Combine(dir, "signed.exe");
        File.WriteAllText(unsignedExe, "u");
        File.WriteAllText(untrustedExe, "t");
        File.WriteAllText(signedExe, "s");

        var entries = new List<InstalledSoftware>
        {
            MakeDesktop("UnsignedApp", dir, $"\"{unsignedExe}\"", AppRegistryScope.CurrentUser, "U"),
            MakeDesktop("UntrustedApp", dir, $"\"{untrustedExe}\"", AppRegistryScope.CurrentUser, "T"),
            MakeDesktop("SignedApp", dir, $"\"{signedExe}\"", AppRegistryScope.CurrentUser, "S"),
        };

        var detector = new ZombieUninstallerDetector(signatureChecker: path => path switch
        {
            var p when p.EndsWith("unsigned.exe", StringComparison.OrdinalIgnoreCase) => AuthenticodeStatus.Unsigned,
            var p when p.EndsWith("untrusted.exe", StringComparison.OrdinalIgnoreCase) => AuthenticodeStatus.Untrusted,
            _ => AuthenticodeStatus.Valid,
        });

        var found = detector.Detect(entries, checkSignatures: true, TestContext.Current.CancellationToken);
        Assert.Equal(2, found.Count);
        Assert.Contains(found, f => f.DisplayName == "UnsignedApp" && f.Reason == ZombieReason.UnsignedOrUntrustedBinary && f.SignatureStatus == AuthenticodeStatus.Unsigned);
        Assert.Contains(found, f => f.DisplayName == "UntrustedApp" && f.Reason == ZombieReason.UnsignedOrUntrustedBinary && f.SignatureStatus == AuthenticodeStatus.Untrusted);
    }

    [Theory]
    [InlineData("RpcSs")]
    [InlineData("RpcEptMapper")]
    [InlineData("DcomLaunch")]
    [InlineData("Winmgmt")]
    [InlineData("EventLog")]
    [InlineData("WinDefend")]
    [InlineData("WdNisSvc")]
    [InlineData("SecurityHealthService")]
    [InlineData("mpssvc")]
    [InlineData("BFE")]
    [InlineData("CryptSvc")]
    [InlineData("SamSs")]
    [InlineData("Schedule")]
    [InlineData("wuauserv")]
    [InlineData("TrustedInstaller")]
    [InlineData("OpenPCManagerHelper")]
    [InlineData("MicrosoftEdgeElevationService")]
    [InlineData("WindowsUpdateExtra")]
    [InlineData("WpnUserService_12345")]
    [InlineData("")]
    [InlineData("bad/name")]
    [InlineData("bad\\name")]
    public void ThirdPartyServicePolicy_LocksCoreAndInvalidServices(string name)
    {
        Assert.True(ThirdPartyServicePolicy.IsProtectedService(name, @"C:\Program Files\Acme\svc.exe", isMicrosoftSigned: false));
    }

    [Fact]
    public void ThirdPartyServicePolicy_LocksSvchostAndMicrosoftSignedSystemRoot()
    {
        const string winRoot = @"C:\Windows";

        Assert.True(ThirdPartyServicePolicy.IsProtectedService(
            "CustomHost", @"C:\Windows\System32\svchost.exe -k netsvcs", isMicrosoftSigned: false, systemRoot: winRoot));
        Assert.True(ThirdPartyServicePolicy.IsProtectedService(
            "CustomSysBin", @"C:\Windows\System32\custom.exe", isMicrosoftSigned: true, systemRoot: winRoot));
        Assert.True(ThirdPartyServicePolicy.IsProtectedService(
            "CustomSysRoot", @"\SystemRoot\System32\custom.exe", isMicrosoftSigned: true, systemRoot: winRoot));
        Assert.True(ThirdPartyServicePolicy.IsProtectedService(
            "CustomEnvRoot", @"%SystemRoot%\System32\custom.exe", isMicrosoftSigned: true, systemRoot: winRoot));

        Assert.True(ThirdPartyServicePolicy.IsDriverServiceType(0x01));
        Assert.True(ThirdPartyServicePolicy.IsDriverServiceType(0x02));
        Assert.False(ThirdPartyServicePolicy.IsDriverServiceType(0x10));

        Assert.True(ThirdPartyServicePolicy.IsProtectedStartMode(ServiceStartMode.Boot));
        Assert.True(ThirdPartyServicePolicy.IsProtectedStartMode(ServiceStartMode.System));
        Assert.False(ThirdPartyServicePolicy.IsProtectedStartMode(ServiceStartMode.Auto));
        Assert.False(ThirdPartyServicePolicy.IsProtectedStartMode(ServiceStartMode.Manual));
    }

    [Fact]
    public void ThirdPartyServicePolicy_AllowsNonMicrosoftThirdPartyService()
    {
        Assert.False(ThirdPartyServicePolicy.IsProtectedService(
            "AcmeUpdater",
            "\"C:\\Program Files\\Acme Corp\\updater.exe\" --service",
            isMicrosoftSigned: false,
            systemRoot: @"C:\Windows"));

        Assert.Equal(
            @"C:\Program Files\Acme Corp\updater.exe",
            ThirdPartyServicePolicy.ExtractExecutablePath("\"C:\\Program Files\\Acme Corp\\updater.exe\" --service", @"C:\Windows"));
        Assert.Equal(
            @"C:\Windows\System32\foo.exe",
            ThirdPartyServicePolicy.ExtractExecutablePath(@"\??\C:\Windows\System32\foo.exe -k", @"C:\Windows"));
        Assert.Equal(
            @"C:\Windows\System32\bar.exe",
            ThirdPartyServicePolicy.ExtractExecutablePath(@"\SystemRoot\System32\bar.exe", @"C:\Windows"));
    }

    [Fact]
    public void ServiceBackupStore_AtomicSaveLoadPreserveAndRemove()
    {
        var path = Path.Combine(_tempDir.FullName, "backups", "service-backups.json");
        var store = new ServiceBackupStore(path);
        var now = new DateTimeOffset(2026, 12, 28, 6, 0, 0, TimeSpan.Zero);

        Assert.Empty(store.LoadAll());
        Assert.Null(store.Get("AcmeUpdater"));

        var first = new ServiceBackupEntry("AcmeUpdater", "Acme Updater", ServiceStartMode.Auto, @"C:\Acme\u.exe", now);
        var duplicate = new ServiceBackupEntry("acmeupdater", "Acme Updater", ServiceStartMode.Manual, @"C:\Acme\u.exe", now.AddMinutes(5));

        Assert.True(store.SaveOriginalIfAbsent(first));
        Assert.False(store.SaveOriginalIfAbsent(duplicate));

        // Original start mode must be preserved and lookup must be case-insensitive.
        var loaded = store.Get("ACMEUPDATER");
        Assert.NotNull(loaded);
        Assert.Equal(ServiceStartMode.Auto, loaded.OriginalStartMode);
        Assert.Equal(first.BackedUpAtUtc, loaded.BackedUpAtUtc);

        // No leftover .tmp files after atomic save.
        var dir = Path.GetDirectoryName(path)!;
        Assert.Empty(Directory.EnumerateFiles(dir, "*.tmp"));

        Assert.True(store.Remove("acmeupdater"));
        Assert.False(store.Remove("acmeupdater"));
        Assert.Empty(store.LoadAll());
    }

    [Fact]
    public void ServiceBackupStore_RefusesOverwriteOnCorruptJsonAndFiltersInvalidEntries()
    {
        var path = Path.Combine(_tempDir.FullName, "corrupt-backups.json");
        const string corrupt = "{not valid json!!!";
        File.WriteAllText(path, corrupt);

        var store = new ServiceBackupStore(path);
        Assert.Empty(store.LoadAll());

        // Strict write refuses to overwrite a corrupt backup file (Codex P1-3).
        var entry = new ServiceBackupEntry(
            "ValidSvc", "Valid Service", ServiceStartMode.Manual, @"C:\Valid\svc.exe",
            new DateTimeOffset(2026, 12, 28, 6, 30, 0, TimeSpan.Zero));
        Assert.Throws<System.Text.Json.JsonException>(() => store.SaveOriginalIfAbsent(entry));
        Assert.Equal(corrupt, File.ReadAllText(path));

        // Invalid entries inside valid JSON array are ignored on load.
        File.WriteAllText(path, """
            [
              { "ServiceName": "", "DisplayName": "Empty", "OriginalStartMode": "Auto", "BinaryPath": "C:\\a.exe", "BackedUpAtUtc": "2026-12-28T06:00:00Z" },
              { "ServiceName": "BadMode", "DisplayName": "Bad", "OriginalStartMode": "Unknown", "BinaryPath": "C:\\b.exe", "BackedUpAtUtc": "2026-12-28T06:00:00Z" },
              { "ServiceName": "GoodSvc", "DisplayName": "Good", "OriginalStartMode": "Auto", "BinaryPath": "C:\\c.exe", "BackedUpAtUtc": "2026-12-28T06:00:00Z" }
            ]
            """);
        var filtered = store.LoadAll();
        Assert.Single(filtered);
        Assert.Equal("GoodSvc", filtered[0].ServiceName);
    }

    private static InstalledSoftware MakeDesktop(
        string name,
        string? installLocation,
        string uninstallCmd,
        AppRegistryScope scope,
        string keyName,
        bool isProtected = false) =>
        new(
            Id: UninstallPolicy.MakeId(scope, keyName),
            Name: name,
            Publisher: "TestVendor",
            Version: "1.0.0",
            Kind: AppInstallKind.Desktop,
            Scope: scope,
            EstimatedBytes: 1024,
            InstalledOn: null,
            InstallLocation: installLocation,
            UninstallCommand: uninstallCmd,
            PackageFullName: null,
            IsProtected: isProtected,
            RegistryKeyName: keyName);
}
