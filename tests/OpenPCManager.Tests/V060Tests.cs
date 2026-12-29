using System.Xml.Linq;
using OpenPCManager.App.Controls;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Recovery;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using OpenPCManager.Core.Theming;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class V060Tests
{
    [Fact]
    public void HistoryViewModel_RecoveryCenter_FiltersCategoriesAndDispatchesRestore()
    {
        var now = DateTimeOffset.UtcNow;
        RecoveryCenterItem? invoked = null;
        var items = new List<RecoveryCenterItem>
        {
            new("q1", RecoverySourceKind.Quarantine, RecoveryCategory.Quarantine, now, "Quarantine A", "12 MB", RecoveryCapability.DirectRestore, "q1", Bytes: 12_000_000),
            new("p1", RecoverySourceKind.EnvPathUser, RecoveryCategory.SystemSettings, now.AddMinutes(-5), "User PATH", "Before clean", RecoveryCapability.DirectRestore, "p1"),
            new("m1", RecoverySourceKind.EnvPathMachine, RecoveryCategory.SystemSettings, now.AddMinutes(-10), "Machine PATH", "Admin", RecoveryCapability.InstalledOnly, "m1"),
            new("l1", RecoverySourceKind.OperationLog, RecoveryCategory.CleanupLog, now.AddHours(-1), "Clean log", "3 items", RecoveryCapability.Irreversible),
        };

        var vm = new HistoryViewModel(
            new OverlayViewModel(),
            loadRecoveryItems: () => items,
            invokeRecoveryAction: i => invoked = i);

        Assert.True(vm.HasRecoveryCenter);
        Assert.Equal("4", vm.TotalBackupCountText);
        Assert.Equal("2", vm.ReversibleCountText);
        Assert.Equal(4, vm.FilteredRecoveryItems.Count);

        vm.SelectCategoryCommand.Execute(RecoveryCategory.SystemSettings);
        Assert.Equal(2, vm.FilteredRecoveryItems.Count);
        Assert.True(vm.FilteredRecoveryItems[0].CanAct);
        Assert.Equal(Tone.Good, vm.FilteredRecoveryItems[0].CapabilityTone);
        Assert.False(vm.FilteredRecoveryItems[1].CanAct);
        Assert.Equal(Tone.Neutral, vm.FilteredRecoveryItems[1].CapabilityTone);

        vm.InvokeRecoveryCommand.Execute(vm.FilteredRecoveryItems[0]);
        Assert.NotNull(invoked);
        Assert.Equal("p1", invoked!.Id);

        vm.InvokeRecoveryCommand.Execute(vm.FilteredRecoveryItems[1]); // InstalledOnly cannot invoke
        Assert.Equal("p1", invoked.Id);

        vm.SelectCategoryCommand.Execute(RecoveryCategory.CleanupLog);
        Assert.Single(vm.FilteredRecoveryItems);
        Assert.False(vm.FilteredRecoveryItems[0].CanAct);
    }

    [Fact]
    public void SpaceSnapshotStore_SavesRotatesAndVerifiesReadBack()
    {
        var tempDir = Directory.CreateTempSubdirectory("opcm-space-hist-");
        try
        {
            var storePath = Path.Combine(tempDir.FullName, "snapshots.json");
            var store = new SpaceSnapshotStore(storePath);
            var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

            for (var i = 0; i < SpaceSnapshotStore.MaxSnapshots + 5; i++)
            {
                var snap = new SpaceHistorySnapshot(
                    Id: $"snap-{i}",
                    RootPath: @"C:\",
                    CapturedAtUtc: t0.AddHours(i),
                    TotalBytes: 1_000_000L + i * 1000,
                    TotalFiles: 100 + i,
                    TotalFolders: 10,
                    Directories:
                    [
                        new SpaceDirSnapshotEntry(@"C:\Data", "Data", 500_000L + i * 1000, 50, 1),
                    ]);
                Assert.True(store.SaveSnapshot(snap));
            }

            var loaded = store.LoadForRoot(@"C:\");
            Assert.Equal(SpaceSnapshotStore.MaxSnapshots, loaded.Count);
            Assert.Equal("snap-34", loaded[0].Id);
            Assert.Equal("snap-5", loaded[^1].Id);
            Assert.True(new FileInfo(storePath).Length <= SpaceSnapshotStore.MaxStoreFileBytes);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void SpaceDiffAnalyzer_RanksGrowingAndShrinkingDirectories()
    {
        var t0 = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        var baseline = new SpaceHistorySnapshot(
            "b1", @"C:\", t0, 1_000, 10, 4,
            [
                new(@"C:\Cache", "Cache", 200, 2, 1),
                new(@"C:\OldLogs", "OldLogs", 500, 5, 1),
                new(@"C:\Stable", "Stable", 100, 1, 1),
                new(@"C:\Deleted", "Deleted", 200, 2, 1),
            ]);
        var current = new SpaceHistorySnapshot(
            "c1", @"C:\", t0.AddDays(2), 1_300, 12, 4,
            [
                new(@"C:\Cache", "Cache", 700, 4, 1),
                new(@"C:\OldLogs", "OldLogs", 100, 1, 1),
                new(@"C:\Stable", "Stable", 100, 1, 1),
                new(@"C:\NewDir", "NewDir", 400, 6, 1),
            ]);

        var report = SpaceDiffAnalyzer.Compare(baseline, current);
        Assert.Equal(300, report.TotalDeltaBytes);
        Assert.Equal(TimeSpan.FromDays(2), report.Elapsed);

        Assert.Equal(2, report.TopGrowing.Count);
        Assert.Equal("Cache", report.TopGrowing[0].Name);
        Assert.Equal(500, report.TopGrowing[0].DeltaBytes);
        Assert.Equal("NewDir", report.TopGrowing[1].Name);
        Assert.Equal(400, report.TopGrowing[1].DeltaBytes);

        Assert.Equal(2, report.TopShrinking.Count);
        Assert.Equal("OldLogs", report.TopShrinking[0].Name);
        Assert.Equal(-400, report.TopShrinking[0].DeltaBytes);
        Assert.Equal("Deleted", report.TopShrinking[1].Name);
        Assert.Equal(-200, report.TopShrinking[1].DeltaBytes);
    }

    [Fact]
    public async Task SpaceViewModel_HistoryTab_ComputesDeltasFromSavedSnapshots()
    {
        var tempDir = Directory.CreateTempSubdirectory("opcm-space-vm-");
        try
        {
            var store = new SpaceSnapshotStore(Path.Combine(tempDir.FullName, "snapshots.json"));
            var t0 = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);
            store.SaveSnapshot(new SpaceHistorySnapshot(
                "old", tempDir.FullName, t0, 100_000, 5, 2,
                [
                    new(Path.Combine(tempDir.FullName, "Grow"), "Grow", 20_000, 2, 1),
                    new(Path.Combine(tempDir.FullName, "Shrink"), "Shrink", 80_000, 3, 1),
                ]));

            var rootNode = new SpaceNode(
                "Root", tempDir.FullName, true, 160_000, 6, 2,
                [
                    new("Grow", Path.Combine(tempDir.FullName, "Grow"), true, 110_000, 4, 0, []),
                    new("Shrink", Path.Combine(tempDir.FullName, "Shrink"), true, 50_000, 2, 0, []),
                ]);
            var scanSnap = new SpaceSnapshot(
                tempDir.FullName, t0.AddHours(6), t0.AddHours(6).AddSeconds(5), SpaceScanStatus.Complete,
                rootNode, [], 0, 0, 0, 0, 0);

            var session = new SpaceSession((_, _, _) => scanSnap);
            await session.StartAsync(tempDir.FullName);

            var vm = new SpaceViewModel(
                session,
                [new SpaceRootOption("Test", tempDir.FullName)],
                openCleanup: () => { },
                snapshotStore: store);

            Assert.True(vm.HasHistoryTab);
            vm.SaveSnapshotCommand.Execute(null);
            vm.SelectTabCommand.Execute(SpaceTab.History);
            Assert.True(vm.IsHistoryTab);
            Assert.True(vm.HasDiffReport);
            Assert.Equal("2", vm.SnapshotCountText);
            Assert.Single(vm.GrowingDeltas);
            Assert.Equal("Grow", vm.GrowingDeltas[0].Name);
            Assert.StartsWith("+", vm.GrowingDeltas[0].DeltaText);
            Assert.Single(vm.ShrinkingDeltas);
            Assert.Equal("Shrink", vm.ShrinkingDeltas[0].Name);
            Assert.StartsWith("-", vm.ShrinkingDeltas[0].DeltaText);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void RuleExplanationCatalog_AllDefaultRulesResolveValidFourLangKeysAndTruthfulRecovery()
    {
        var dir = AppContext.BaseDirectory;
        var repoRoot = dir;
        while (repoRoot is not null && !File.Exists(Path.Combine(repoRoot, "OpenPCManager.slnx")))
        {
            repoRoot = Directory.GetParent(repoRoot)?.FullName;
        }

        Assert.NotNull(repoRoot);
        var resxDir = Path.Combine(repoRoot!, "src", "OpenPCManager.App", "Resources");
        var resxFiles = new[] { "Strings.resx", "Strings.zh-Hans.resx", "Strings.zh-Hant.resx", "Strings.de.resx" };
        var keyMaps = resxFiles.ToDictionary(
            f => f,
            f => XDocument.Load(Path.Combine(resxDir, f))
                .Root!.Elements("data")
                .Select(e => e.Attribute("name")?.Value)
                .Where(n => !string.IsNullOrEmpty(n))
                .ToHashSet(StringComparer.Ordinal)!);

        foreach (var rule in ScanRules.Default)
        {
            var exp = RuleExplanationCatalog.Resolve(rule.Id, rule.Risk, rule.Action, rule.NeedsNetwork);
            Assert.NotEmpty(exp.ProtectedKeys);

            if (rule.Action == CleanAction.Quarantine)
            {
                Assert.Equal("Explain_Recovery_Quarantine", exp.RecoveryKey);
            }
            else
            {
                Assert.NotEqual("Explain_Recovery_Quarantine", exp.RecoveryKey);
            }

            foreach (var key in exp.ProtectedKeys.Append(exp.WhyCleanableKey).Append(exp.RecoveryKey))
            {
                foreach (var (file, keys) in keyMaps)
                {
                    Assert.True(keys.Contains(key), $"Missing key '{key}' in {file} for rule '{rule.Id}'.");
                }
            }
        }
    }

    [Fact]
    public async Task WorkbenchViewModel_ExcludeCurrentRule_UnselectsAndMarksExcluded()
    {
        var rule = new ScanRule("browser.edge.cache", Risk.Low, false, @"%LocalAppData%\Microsoft\Edge\User Data\Default\Cache");
        var file = new ScannedFile(
            @"C:\Users\demo\AppData\Local\Microsoft\Edge\User Data\Default\Cache\a.bin",
            new FileFacts(new FileIdentity(1, 0, 1), 4096, DateTime.UtcNow.AddDays(-2), 1),
            Counted: true,
            FreesSpace: true);
        var snapshot = new ScanSnapshot(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            "S-1-5-21-test",
            ScanRules.Version,
            ScanStatus.Complete,
            [new ScanCandidate(rule, [new ScanBase("%LocalAppData%", @"C:\Users\demo\AppData\Local")], [file])],
            []);

        var session = new ScanSession((_, _) => snapshot);
        await session.StartAsync();

        string? excludedId = null;
        var vm = new WorkbenchViewModel(
            new OverlayViewModel(),
            session,
            excludeRule: (id, _) => { excludedId = id; return true; },
            isRuleExcluded: id => string.Equals(id, excludedId, StringComparison.OrdinalIgnoreCase));

        Assert.NotNull(vm.Current);
        Assert.True(vm.Current!.IsSelected);
        Assert.True(vm.CanExcludeCurrentRule);
        Assert.NotEmpty(vm.Current.ProtectedItems);

        vm.ExcludeCurrentRuleCommand.Execute(null);
        Assert.Equal("browser.edge.cache", excludedId);
        Assert.True(vm.Current.IsRuleExcluded);
        Assert.False(vm.Current.IsSelected);
        Assert.False(vm.CanExcludeCurrentRule);
        Assert.DoesNotContain("browser.edge.cache", session.Chosen);
    }

    [Fact]
    public void ThemeStyleRegistry_BuiltInThemesHaveValidHexTokens()
    {
        Assert.True(ThemeStyleRegistry.BuiltIn.Count >= 4);
        foreach (var theme in ThemeStyleRegistry.BuiltIn)
        {
            Assert.True(ThemeStyleRegistry.IsValidId(theme.Id));
            Assert.True(ThemeStyleRegistry.IsValidHex(theme.PreviewPrimaryHex));
            Assert.True(ThemeStyleRegistry.IsValidHex(theme.PreviewSecondaryHex));
            Assert.True(ThemeStyleRegistry.IsValidHex(theme.PreviewSurfaceHex));
            Assert.True(theme.Light.AllHexValid(), $"Invalid Light token in {theme.Id}");
            Assert.True(theme.Dark.AllHexValid(), $"Invalid Dark token in {theme.Id}");
            Assert.True(ThemeStyleRegistry.IsValidHex(theme.Artwork.FallbackLightStart));
            Assert.True(ThemeStyleRegistry.IsValidHex(theme.Artwork.FallbackLightEnd));
            Assert.True(ThemeStyleRegistry.IsValidHex(theme.Artwork.FallbackDarkStart));
            Assert.True(ThemeStyleRegistry.IsValidHex(theme.Artwork.FallbackDarkEnd));
        }

        Assert.Equal("sky-blue", ThemeStyleRegistry.Resolve("nonexistent-theme").Id);
    }

    [Fact]
    public void ThemeStyleRegistry_ExternalPackRejectsInvalidAndLoadsValidPack()
    {
        var tempDir = Directory.CreateTempSubdirectory("opcm-themes-");
        try
        {
            var validTokens = ThemeStyleRegistry.Default.Light;
            var validDark = ThemeStyleRegistry.Default.Dark;

            var badDir = Path.Combine(tempDir.FullName, "bad-id");
            Directory.CreateDirectory(badDir);
            File.WriteAllText(Path.Combine(badDir, "theme.json"),
                System.Text.Json.JsonSerializer.Serialize(new ExternalThemePackManifest(
                    "../evil", "Evil", "Bad", "#112233", "#445566", "#FFFFFF", validTokens, validDark)));

            var mismatchDir = Path.Combine(tempDir.FullName, "folder-a");
            Directory.CreateDirectory(mismatchDir);
            File.WriteAllText(Path.Combine(mismatchDir, "theme.json"),
                System.Text.Json.JsonSerializer.Serialize(new ExternalThemePackManifest(
                    "folder-b", "Mismatch", "Bad", "#112233", "#445566", "#FFFFFF", validTokens, validDark)));

            var goodDir = Path.Combine(tempDir.FullName, "ocean-teal");
            Directory.CreateDirectory(goodDir);
            File.WriteAllText(Path.Combine(goodDir, "theme.json"),
                System.Text.Json.JsonSerializer.Serialize(new ExternalThemePackManifest(
                    "ocean-teal", "Ocean Teal", "Custom pack", "#0E7490", "#22D3EE", "#F0F9FF", validTokens, validDark)));

            var loaded = ThemeStyleRegistry.LoadExternalPacks(tempDir.FullName);
            var single = Assert.Single(loaded);
            Assert.Equal("ocean-teal", single.Id);
            Assert.False(single.IsBuiltIn);
            Assert.Equal(goodDir, single.Artwork.ExternalFolder);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void AppSettings_ThemeStyleSanitizesInvalidIds()
    {
        var s = new AppSettings { ThemeStyle = "../../hack" }.Sanitize();
        Assert.Equal(ThemeStyleRegistry.DefaultId, s.ThemeStyle);

        var ok = new AppSettings { ThemeStyle = "emerald-forest" }.Sanitize();
        Assert.Equal("emerald-forest", ok.ThemeStyle);
    }

    private sealed class FixedMeter(double cpu, long memUsed, long memTotal, long diskUsed, long diskTotal) : OpenPCManager.Core.ISystemMeter
    {
        public OpenPCManager.Core.ResourceSample Sample() =>
            new(cpu, memUsed, memTotal, diskUsed, diskTotal, 0, 0);
    }

    [Fact]
    public void TrayViewModel_PopulatesMeterRatiosAndTogglesMonitor()
    {
        var visible = false;
        var openedPage = Page.Settings;
        var vm = new TrayViewModel(
            new FixedMeter(45, 8, 16, 75, 100),
            () => OpenPCManager.Core.HealthSnapshot.Sample,
            () => (true, 3, 1),
            p => openedPage = p,
            () => { },
            () => { },
            isMonitorVisible: () => visible,
            toggleMonitor: () => visible = !visible);

        Assert.True(vm.HasMonitorToggle);
        Assert.False(vm.IsDesktopMonitorVisible);
        Assert.Equal(0.45, vm.CpuRatio, 3);
        Assert.Equal(0.50, vm.MemoryRatio, 3);
        Assert.Equal(0.75, vm.DiskUsedRatio, 3);

        vm.ToggleMonitorCommand.Execute(null);
        Assert.True(visible);
        Assert.True(vm.IsDesktopMonitorVisible);

        vm.QuickCheckCommand.Execute(null);
        Assert.Equal(Page.Home, openedPage);
    }

    [Fact]
    public void MainViewModel_IsAllowedProjectUrl_EnforcesStrictAllowList()
    {
        Assert.True(MainViewModel.IsAllowedProjectUrl("https://openpcmanager.com"));
        Assert.True(MainViewModel.IsAllowedProjectUrl("https://openpcmanager.com/"));
        Assert.True(MainViewModel.IsAllowedProjectUrl("https://web.casa"));
        Assert.True(MainViewModel.IsAllowedProjectUrl("https://github.com/web-casa/openPCManager"));
        Assert.True(MainViewModel.IsAllowedProjectUrl("https://github.com/lepoco/wpfui"));
        Assert.False(MainViewModel.IsAllowedProjectUrl("http://openpcmanager.com"));
        Assert.False(MainViewModel.IsAllowedProjectUrl("https://evil.example/phish"));
        Assert.False(MainViewModel.IsAllowedProjectUrl("file:///C:/Windows/System32/calc.exe"));
        Assert.False(MainViewModel.IsAllowedProjectUrl("javascript:alert(1)"));
    }

    [Fact]
    public void MsixPackaging_ManifestTemplateAndVisualAssetsAreValid()
    {
        var dir = AppContext.BaseDirectory;
        var repoRoot = dir;
        while (repoRoot is not null && !File.Exists(Path.Combine(repoRoot, "OpenPCManager.slnx")))
        {
            repoRoot = Directory.GetParent(repoRoot)?.FullName;
        }

        Assert.NotNull(repoRoot);
        var msixDir = Path.Combine(repoRoot!, "packaging", "msix");
        var templatePath = Path.Combine(msixDir, "Package.appxmanifest.template");
        Assert.True(File.Exists(templatePath));

        var expanded = File.ReadAllText(templatePath)
            .Replace("__VERSION__", "0.6.0")
            .Replace("__ARCH__", "x64");
        var doc = XDocument.Parse(expanded);
        var ns = XNamespace.Get("http://schemas.microsoft.com/appx/manifest/foundation/windows10");
        var identity = doc.Root!.Element(ns + "Identity");
        Assert.NotNull(identity);
        Assert.Equal("53660AlanM.openpcmanager", identity!.Attribute("Name")?.Value);
        Assert.Equal("CN=84AC3716-04E0-4D67-8951-0D3E51674CA0", identity.Attribute("Publisher")?.Value);
        Assert.Equal("0.6.0.0", identity.Attribute("Version")?.Value);
        Assert.Equal("x64", identity.Attribute("ProcessorArchitecture")?.Value);

        var props = doc.Root.Element(ns + "Properties");
        Assert.Equal("AlanM.", props?.Element(ns + "PublisherDisplayName")?.Value);

        var assetsDir = Path.Combine(msixDir, "Assets");
        var expectedAssets = new (string File, int Width, int Height)[]
        {
            ("StoreLogo.png", 50, 50),
            ("Square44x44Logo.png", 44, 44),
            ("Square150x150Logo.png", 150, 150),
            ("Wide310x150Logo.png", 310, 150),
            ("Square310x310Logo.png", 310, 310),
            ("SplashScreen.png", 620, 300),
        };
        foreach (var (file, w, h) in expectedAssets)
        {
            var full = Path.Combine(assetsDir, file);
            Assert.True(File.Exists(full), $"Missing MSIX asset: {file}");
            using var img = System.Drawing.Image.FromFile(full);
            Assert.Equal(w, img.Width);
            Assert.Equal(h, img.Height);
        }
    }
}
