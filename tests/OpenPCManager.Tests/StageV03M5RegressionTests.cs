using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class StageV03M5RegressionTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("opcm-v03-m5-");
    private readonly ECDsa _signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly IReadOnlyDictionary<string, string> _trustedKeys;
    private readonly DateTimeOffset _now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    public StageV03M5RegressionTests()
    {
        _trustedKeys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["test-key"] = _signingKey.ExportSubjectPublicKeyInfoPem(),
        };
    }

    public void Dispose()
    {
        _signingKey.Dispose();
        _root.Delete(recursive: true);
    }

    [Theory]
    [InlineData(@"%LocalAppData%\Google\Chrome\User Data", "*", true)]
    [InlineData(@"%LocalAppData%\Microsoft\Edge\User Data", "*", true)]
    [InlineData(@"%UserProfile%\Docu*", "*", true)]
    [InlineData(@"%UserProfile%\AppData\Roaming\Microsoft\Protect\*", "*", true)]
    [InlineData(@"%UserProfile%\AppData\Roaming\Microsoft\Credentials", "*", true)]
    [InlineData(@"%LocalAppData%\Packages\*\LocalState", "*", true)]
    [InlineData(@"%LocalAppData%\SampleApp\Cache", "Cook*", true)]
    public void RulePackPolicy_RejectsWildcardAndBroadSensitiveTargets(string root, string pattern, bool recurse)
    {
        Assert.False(RulePackPolicy.IsSafeRuleTarget(new ScanTarget(root, pattern, recurse)));
    }

    [Theory]
    [InlineData("99.0.0")]
    [InlineData("invalid-ver")]
    public void RulePackVerifier_RejectsHigherOrInvalidMinAppVersion(string minAppVersion)
    {
        var rev = RulePackPolicy.BuiltInRevision + 1;
        var payload = new RulePackPayload(
            RulePackPolicy.PayloadSchemaVersion,
            Revision: rev,
            RulesVersion: $"{rev}.0",
            IssuedAtUtc: _now.AddMinutes(-1),
            ExpiresAtUtc: _now.AddDays(7),
            MinAppVersion: minAppVersion,
            Choices: [new("Sample App Cache", "app.sample.cache", Risk.Low, false)],
            Winapp2Ini: """
                [Sample App Cache]
                DetectFile=%LocalAppData%\SampleApp
                FileKey1=%LocalAppData%\SampleApp\Cache|*.*|RECURSE
                """);
        var signed = RulePackSigner.Sign(payload, _signingKey, "test-key");
        var result = RulePackVerifier.VerifyAndBuild(
            signed, _trustedKeys, Winapp2Rules.TryReadStrict, RuleCatalog.CoreProtectedRuleIds, new FixedClock(_now));
        Assert.Equal(RulePackStatus.UnsupportedContent, result.Status);
    }

    [Fact]
    public void RulePackStore_RejectsSameRevisionConflict_AndLeavesNoTmpFiles()
    {
        var storePath = Path.Combine(_root.FullName, "rules", "active-pack.opcm-rules.json");
        var store = new RulePackStore(storePath, _trustedKeys, new FixedClock(_now));

        var rev = RulePackPolicy.BuiltInRevision + 1;
        RulePackPayload Make(string appFolder) => new(
            RulePackPolicy.PayloadSchemaVersion,
            Revision: rev,
            RulesVersion: $"{rev}.0",
            IssuedAtUtc: _now.AddMinutes(-1),
            ExpiresAtUtc: _now.AddDays(7),
            MinAppVersion: "0.3.0",
            Choices: [new("Sample App Cache", "app.sample.cache", Risk.Low, false)],
            Winapp2Ini: $"""
                [Sample App Cache]
                DetectFile=%LocalAppData%\{appFolder}
                FileKey1=%LocalAppData%\{appFolder}\Cache|*.*|RECURSE
                """);

        var (s1, active1) = store.ImportBytes(RulePackSigner.Sign(Make("AppOne"), _signingKey, "test-key"));
        Assert.Equal(RulePackStatus.Ok, s1);
        Assert.Equal(rev, active1.ActivePack?.Revision);

        var (s2, active2) = store.ImportBytes(RulePackSigner.Sign(Make("AppTwo"), _signingKey, "test-key"));
        Assert.Equal(RulePackStatus.Downgrade, s2);
        Assert.Equal(active1.ActivePack?.PayloadSha256, active2.ActivePack?.PayloadSha256);

        var tmpFiles = Directory.GetFiles(Path.GetDirectoryName(storePath)!, "*.tmp");
        Assert.Empty(tmpFiles);
    }

    [Fact]
    public void SettingsStore_PersistsAllowOnlineRuleCheck()
    {
        var path = Path.Combine(_root.FullName, "settings.json");
        var store = new SettingsStore(path);
        var settings = new AppSettings { AllowOnlineRuleCheck = true };
        Assert.True(store.Save(settings));
        var reloaded = store.Load();
        Assert.True(reloaded.AllowOnlineRuleCheck);
    }

    [Fact]
    public void LargeFileScanner_IntMaxResults_DoesNotOverflow()
    {
        var now = DateTime.UtcNow;
        var reader = new EmptyFileReader();
        var scanner = new LargeFileScanner(reader, new FixedClock(new DateTimeOffset(now, TimeSpan.Zero)));
        var snap = scanner.Scan(_root.FullName, new LargeFileScanOptions(MinBytes: 1024, MaxResults: int.MaxValue), TestContext.Current.CancellationToken);
        Assert.Equal(SpaceScanStatus.Complete, snap.Status);
    }

    [Fact]
    public void ApprovedUserFileRecycle_HasNoPublicConstructors_AndRejectsInvalidKeptCopies()
    {
        Assert.Empty(typeof(ApprovedUserFileRecycle).GetConstructors(BindingFlags.Public | BindingFlags.Instance));

        var now = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var gate = new ApprovalGate(new FixedClock(new DateTimeOffset(now, TimeSpan.Zero)));
        var target = new UserFileRecycleTarget(Path.Combine(_root.FullName, "dup_a.bin"), new(1, 0, 1), 1000, now, "dup-1");
        var kept1 = new UserFileRecycleTarget(Path.Combine(_root.FullName, "dup_b.bin"), new(1, 0, 2), 1000, now, "dup-1");
        var kept2 = new UserFileRecycleTarget(Path.Combine(_root.FullName, "dup_c.bin"), new(1, 0, 3), 1000, now, "dup-1");
        var otherGroupKept = new UserFileRecycleTarget(Path.Combine(_root.FullName, "other.bin"), new(1, 0, 4), 1000, now, "dup-2");
        var totals = new Dictionary<string, int> { ["dup-1"] = 3 };

        // keptCopies rejected on LargeFile source.
        Assert.False(gate.ProposeUserFileRecycle(
            UserFileRecycleSource.LargeFile,
            [target with { DuplicateGroupId = null }],
            keptCopies: [kept1]));

        // keptCopies overlapping a recycle target rejected.
        Assert.False(gate.ProposeUserFileRecycle(
            UserFileRecycleSource.DuplicateFile,
            [target],
            totals,
            keptCopies: [target]));

        // keptCopies missing a touched duplicate group rejected.
        Assert.False(gate.ProposeUserFileRecycle(
            UserFileRecycleSource.DuplicateFile,
            [target],
            totals,
            keptCopies: [otherGroupKept]));

        // Valid keptCopies succeeds and changing keptCopies changes TargetsHash.
        Assert.True(gate.ProposeUserFileRecycle(UserFileRecycleSource.DuplicateFile, [target], totals, keptCopies: [kept1]));
        var approved1 = gate.ApproveUserFileRecycle(UserFileRecycleSource.DuplicateFile, [target]);
        Assert.NotNull(approved1);
        Assert.Single(approved1.KeptCopies);

        Assert.True(gate.ProposeUserFileRecycle(UserFileRecycleSource.DuplicateFile, [target], totals, keptCopies: [kept2]));
        var approved2 = gate.ApproveUserFileRecycle(UserFileRecycleSource.DuplicateFile, [target]);
        Assert.NotNull(approved2);
        Assert.NotEqual(approved1.TargetsHash, approved2.TargetsHash);
    }

    [Fact]
    public void UserFileRecycleEngine_SkipsDuplicateWhenKeptCopyVanishesOrChanges()
    {
        var now = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var clock = new FixedClock(new DateTimeOffset(now, TimeSpan.Zero));
        var scope = CleanScope.OnlyUnder(_root.FullName, s => s);

        var targetPath = Path.Combine(_root.FullName, "dup_copy.bin");
        var keptPath = Path.Combine(_root.FullName, "dup_kept.bin");

        var target = new UserFileRecycleTarget(targetPath, new(1, 0, 1), 1000, now, "dup-1");
        var kept = new UserFileRecycleTarget(keptPath, new(1, 0, 2), 1000, now, "dup-1");

        // Kept copy is missing from reader (deleted externally before recycle executes).
        var reader = new DictFileReader
        {
            Facts = { [targetPath] = new(new(1, 0, 1), 1000, now, 1) },
        };
        var mover = new NoOpMover();
        var gate = new ApprovalGate(clock);
        Assert.True(gate.ProposeUserFileRecycle(
            UserFileRecycleSource.DuplicateFile,
            [target],
            new Dictionary<string, int> { ["dup-1"] = 2 },
            keptCopies: [kept]));
        var approval = gate.ApproveUserFileRecycle(UserFileRecycleSource.DuplicateFile, [target])!;

        var engine = new UserFileRecycleEngine(reader, mover, journal: null, clock, scope);
        var summary = engine.Execute(approval, TestContext.Current.CancellationToken);

        Assert.Empty(mover.Recycled);
        var result = Assert.Single(summary.Files);
        Assert.Equal(RecycleFileOutcome.Skipped, result.Outcome);
        Assert.Equal(RecycleFileReason.Modified, result.Reason);
    }

    [Fact]
    public async Task OverlayViewModel_ShowsRecycleResultNote_AndResetsOnNextRequest()
    {
        var now = DateTimeOffset.UtcNow;
        var overlay = new OverlayViewModel();
        var target = new UserFileRecycleTarget(@"D:\Temp\big.iso", new(1, 0, 1), 100_000_000, now);

        overlay.RequestUserFileRecycle(
            UserFileRecycleSource.LargeFile,
            [target],
            (approved, _, _) => new UserFileRecycleSummary(
                Guid.NewGuid(), approved.Source, now, now, false,
                [new(target.FullPath, RecycleFileOutcome.Recycled, RecycleFileReason.None, target.ExpectedBytes, target.ExpectedBytes)],
                target.ExpectedBytes, target.ExpectedBytes, null, null));

        Assert.Contains(@"D:\Temp", overlay.Lines[0].Name);
        await overlay.ConfirmCommand.ExecuteAsync(null);
        Assert.True(overlay.IsResult);
        Assert.Equal(Loc.Get("LargeFiles_ResultRecycleNote"), overlay.Note);

        // Next regular request clears _lastWasRecycle cleanly.
        overlay.Request(Planner.Build(SampleCatalog.Candidates));
        Assert.NotEqual(Loc.Get("LargeFiles_ResultRecycleNote"), overlay.Note);
    }

    [Fact]
    public async Task SpaceViewModel_HidesStaleResultsAndBlocksRecycleWhenRootChanges()
    {
        var now = DateTimeOffset.UtcNow;
        var rootA = @"D:\RootA";
        var rootB = @"D:\RootB";
        var item = new LargeFileItem("uf-1", "a.iso", @"D:\RootA\a.iso", rootA, 200_000_000, now, new(1, 0, 1), 1, LargeFileCategory.InstallerImage);
        var lfSnap = new LargeFileSnapshot(rootA, 100_000_000, now, now, SpaceScanStatus.Complete, [item], 1, 200_000_000, 0, 0, 0, 0, 0);
        var lfSession = new LargeFileSession((_, _, _, _) => lfSnap);
        var spSession = new SpaceSession((r, _, _) => new SpaceSnapshot(r, now, now, SpaceScanStatus.Complete,
            new("A", r, true, 0, 0, 0, []), [], 0, 0, 0, 0, 0));

        SpaceViewModel? spaceVm = null;
        var lfVm = new LargeFilesViewModel(
            lfSession,
            new OverlayViewModel(),
            () => spaceVm?.SelectedRoot?.Path,
            (_, _, _) => throw new InvalidOperationException("Should not execute on stale root."));
        spaceVm = new SpaceViewModel(spSession, [new("A", rootA), new("B", rootB)], () => { }, largeFiles: lfVm);

        await lfSession.StartAsync(rootA, 100_000_000);
        lfVm.Refresh();
        lfVm.Shown[0].IsChecked = true;
        Assert.True(lfVm.HasResult);
        Assert.True(lfVm.CanRecycle);

        spaceVm.SelectedRoot = spaceVm.Roots[1]; // switch to rootB
        Assert.False(lfVm.HasResult);
        Assert.False(lfVm.CanRecycle);
    }

    [Fact]
    public void RecycleBinMover_IsRecycledSuccess_AcceptsSOkAndDontProcessChildrenOnly()
    {
        Assert.True(RecycleBinMover.IsRecycledSuccess(preDeleteCalled: true, abortedNonRecyclable: false, hrDelete: 0, hasNewlyCreatedItem: true));
        Assert.True(RecycleBinMover.IsRecycledSuccess(preDeleteCalled: true, abortedNonRecyclable: false, hrDelete: RecycleBinMover.CopyEngineSDontProcessChildren, hasNewlyCreatedItem: true));

        // Refuse COPYENGINE_S_USER_IGNORED (0x00270005), COPYENGINE_S_PENDING (0x0027000B), E_ABORT, or missing Recycle Bin item.
        Assert.False(RecycleBinMover.IsRecycledSuccess(true, false, 0x00270005, true));
        Assert.False(RecycleBinMover.IsRecycledSuccess(true, false, 0x0027000B, true));
        Assert.False(RecycleBinMover.IsRecycledSuccess(true, false, unchecked((int)0x80004004), true));
        Assert.False(RecycleBinMover.IsRecycledSuccess(false, false, 0, true));
        Assert.False(RecycleBinMover.IsRecycledSuccess(true, true, 0, true));
        Assert.False(RecycleBinMover.IsRecycledSuccess(true, false, 0, false));
    }

    [Fact]
    public void RecycleBinMover_ComInterfaceGuids_MatchWindowsSdk()
    {
        static string GetGuid(string nestedName)
        {
            var type = typeof(RecycleBinMover).GetNestedType(nestedName, BindingFlags.NonPublic);
            Assert.NotNull(type);
            var attr = type.GetCustomAttribute<GuidAttribute>();
            Assert.NotNull(attr);
            return attr.Value.ToLowerInvariant();
        }

        Assert.Equal("43826d1e-e718-42ee-bc55-a1e261c37bfe", GetGuid("IShellItem"));
        Assert.Equal("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8", GetGuid("IFileOperation"));
        Assert.Equal("04b0f1a7-9490-44bc-96e1-4296a31252e2", GetGuid("IFileOperationProgressSink"));
    }

    [Fact]
    public void RecycleBinMover_ProtectsUserProgramsAndAdditionalBrowsers()
    {
        var mover = new RecycleBinMover();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
        {
            Assert.True(mover.IsProtectedUserFilePath(Path.Combine(local, "Programs", "MyApp", "app.exe")));
            Assert.True(mover.IsProtectedUserFilePath(Path.Combine(local, "Vivaldi", "User Data", "Default", "Cookies")));
            Assert.True(mover.IsProtectedUserFilePath(Path.Combine(local, "Opera Software", "Opera Stable", "Cookies")));
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class EmptyFileReader : IFileReader
    {
        public RootState Probe(string directory) => RootState.Directory;
        public IReadOnlyList<DirectoryEntry> List(string directory) => [];
        public FileFacts Identify(string file) => throw new FileNotFoundException(file);
    }

    private sealed class DictFileReader : IFileReader
    {
        public Dictionary<string, FileFacts> Facts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public RootState Probe(string directory) => RootState.Directory;
        public IReadOnlyList<DirectoryEntry> List(string directory) => [];
        public FileFacts Identify(string file) =>
            Facts.TryGetValue(file, out var facts) ? facts : throw new FileNotFoundException(file);
    }

    private sealed class NoOpMover : IRecycleBinMover
    {
        public List<string> Recycled { get; } = [];
        public RecycleFileOutcome TryMoveToRecycleBin(string fullPath, out RecycleFileReason reason)
        {
            Recycled.Add(fullPath);
            reason = RecycleFileReason.None;
            return RecycleFileOutcome.Recycled;
        }
        public bool IsProtectedUserFilePath(string fullPath) => false;
        public long? TryGetVolumeFreeBytes(string fullPath) => 10_000_000_000;
        public bool HasReparsePointOnPath(string fullPath) => false;
        public bool IsCloudOnly(string fullPath) => false;
    }
}
