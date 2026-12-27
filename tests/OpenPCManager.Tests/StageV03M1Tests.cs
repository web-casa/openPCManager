using System.Diagnostics;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class StageV03M1Tests
{
    private static readonly string[] TestProtectedPrefixes =
    [
        @"C:\Windows",
        @"C:\Program Files",
        @"C:\ProgramData\openPCManager",
        @"C:\Users\alice\AppData\Local\Microsoft\Edge\User Data",
    ];

    [Theory]
    [InlineData("movie.mp4", LargeFileCategory.Video)]
    [InlineData("clip.MKV", LargeFileCategory.Video)]
    [InlineData("backup.7z", LargeFileCategory.Archive)]
    [InlineData("data.tar.gz", LargeFileCategory.Archive)]
    [InlineData("windows11.iso", LargeFileCategory.InstallerImage)]
    [InlineData("setup.exe", LargeFileCategory.InstallerImage)]
    [InlineData("disk.vhdx", LargeFileCategory.InstallerImage)]
    [InlineData("report.pdf", LargeFileCategory.Document)]
    [InlineData("design.psd", LargeFileCategory.Document)]
    [InlineData("blob.bin", LargeFileCategory.Other)]
    [InlineData("README", LargeFileCategory.Other)]
    public void UserFileSafetyPolicy_ClassifiesCategories(string fileName, LargeFileCategory expected)
    {
        Assert.Equal(expected, UserFileSafetyPolicy.ClassifyCategory(fileName));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\kernel32.dll", true)]
    [InlineData(@"C:\Program Files\App\app.exe", true)]
    [InlineData(@"C:\ProgramData\openPCManager\pua-backup\item.json", true)]
    [InlineData(@"C:\Users\alice\AppData\Local\Microsoft\Edge\User Data\Default\Cookies", true)]
    [InlineData(@"D:\repo\.git\objects\pack\pack.idx", true)]
    [InlineData(@"C:\$RECYCLE.BIN\S-1-5-21\file.bin", true)]
    [InlineData(@"C:\System Volume Information\data", true)]
    [InlineData(@"\\server\share\big.iso", true)]
    [InlineData(@"relative\big.iso", true)]
    [InlineData(@"C:\", true)]
    [InlineData(@"C:\Users\alice\Downloads\movie.mkv", false)]
    [InlineData(@"C:\Users\alice\AppData\Local\Temp\test\big.bin", false)]
    public void UserFileSafetyPolicy_ProtectsSensitivePaths(string path, bool expectedProtected)
    {
        Assert.Equal(expectedProtected, UserFileSafetyPolicy.IsProtectedPath(path, TestProtectedPrefixes));
    }

    [Fact]
    public void UserFileSafetyPolicy_AllowsDriveRootAsScanDir_ButSkipsProtectedSubdirs()
    {
        Assert.False(UserFileSafetyPolicy.IsProtectedDirectory(@"C:\", TestProtectedPrefixes));
        Assert.True(UserFileSafetyPolicy.IsProtectedDirectory(@"C:\Windows", TestProtectedPrefixes));
        Assert.True(UserFileSafetyPolicy.IsProtectedDirectory(@"D:\project\.git", TestProtectedPrefixes));
        Assert.False(UserFileSafetyPolicy.IsProtectedDirectory(@"C:\Users\alice\Downloads", TestProtectedPrefixes));
    }

    [Fact]
    public void LargeFileScanner_FiltersDedupesBoundsAndSkipsUnsafeEntries()
    {
        var now = DateTime.UtcNow;
        var root = @"D:\ScanTest";
        var idBigVideo = new FileIdentity(1, 0, 100);
        var idArchive = new FileIdentity(1, 0, 101);
        var idIso = new FileIdentity(1, 0, 102);
        var idSmall = new FileIdentity(1, 0, 103);

        var reader = new FakeFileReader
        {
            Probes = { [root] = RootState.Directory },
            Lists =
            {
                [root] =
                [
                    new("video.mp4", EntryKind.File, now),
                    new("video-hardlink.mp4", EntryKind.File, now),
                    new("archive.zip", EntryKind.File, now),
                    new("installer.iso", EntryKind.File, now),
                    new("small.txt", EntryKind.File, now),
                    new("cloud.mkv", EntryKind.CloudOnly, now),
                    new("junction", EntryKind.ReparsePoint, now),
                    new(".git", EntryKind.Directory, now),
                    new("locked", EntryKind.Directory, now),
                    new("swapped.bin", EntryKind.File, now),
                ],
            },
            Facts =
            {
                [Path.Join(root, "video.mp4")] = new(idBigVideo, 500_000_000, now, 2),
                [Path.Join(root, "video-hardlink.mp4")] = new(idBigVideo, 500_000_000, now, 2),
                [Path.Join(root, "archive.zip")] = new(idArchive, 300_000_000, now, 1),
                [Path.Join(root, "installer.iso")] = new(idIso, 200_000_000, now, 1),
                [Path.Join(root, "small.txt")] = new(idSmall, 1_000, now, 1),
            },
            LinkedFiles = { Path.Join(root, "swapped.bin") },
            DeniedDirs = { Path.Join(root, "locked") },
        };

        var scanner = new LargeFileScanner(reader, new FakeClock(now), TestProtectedPrefixes);
        var snap = scanner.Scan(root, new LargeFileScanOptions(MinBytes: 100_000_000, MaxResults: 2), TestContext.Current.CancellationToken);

        Assert.Equal(SpaceScanStatus.Partial, snap.Status);
        Assert.Equal(3, snap.TotalMatchedCount);
        Assert.Equal(1_000_000_000, snap.TotalMatchedBytes);
        Assert.Equal(2, snap.Items.Count);
        Assert.Equal("video-hardlink.mp4", snap.Items[0].Name);
        Assert.Equal("archive.zip", snap.Items[1].Name);
        Assert.Equal(1, snap.HardLinkDuplicates);
        Assert.Equal(1, snap.SkippedCloudOnly);
        Assert.Equal(2, snap.SkippedLinks);
        Assert.Equal(1, snap.SkippedProtectedDirs);
        Assert.Equal(1, snap.SkippedInaccessible);
    }

    [Fact]
    public void LargeFileScanner_RefusesProtectedRoot()
    {
        var now = DateTimeOffset.UtcNow;
        var reader = new FakeFileReader { Probes = { [@"C:\Windows"] = RootState.Directory } };
        var snap = new LargeFileScanner(reader, new FakeClock(now), TestProtectedPrefixes)
            .Scan(@"C:\Windows", new LargeFileScanOptions(MinBytes: 1), TestContext.Current.CancellationToken);

        Assert.Equal(SpaceScanStatus.Partial, snap.Status);
        Assert.Empty(snap.Items);
        Assert.Equal(1, snap.SkippedProtectedDirs);
    }

    [Fact]
    public void ApprovalGate_UserFileRecycle_EnforcesBindingExpiryAndDuplicateMinCopyInvariant()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var gate = new ApprovalGate(clock, TimeSpan.FromMinutes(5));
        var t1 = new UserFileRecycleTarget(@"D:\Data\a.bin", new FileIdentity(1, 0, 1), 100, clock.GetUtcNow());
        var t2 = new UserFileRecycleTarget(@"D:\Data\b.bin", new FileIdentity(1, 0, 2), 100, clock.GetUtcNow());

        // Reject invalid inputs.
        Assert.False(gate.ProposeUserFileRecycle(UserFileRecycleSource.LargeFile, []));
        Assert.False(gate.ProposeUserFileRecycle(UserFileRecycleSource.LargeFile, [t1, t1]));
        Assert.False(gate.ProposeUserFileRecycle(UserFileRecycleSource.LargeFile, [t1 with { FullPath = @"\\srv\share\a.bin" }]));

        // Valid large-file approval is one-time and bound.
        Assert.True(gate.ProposeUserFileRecycle(UserFileRecycleSource.LargeFile, [t1]));
        Assert.Null(gate.ApproveUserFileRecycle(UserFileRecycleSource.LargeFile, [t1 with { ExpectedBytes = 101 }]));
        Assert.True(gate.ProposeUserFileRecycle(UserFileRecycleSource.LargeFile, [t1]));
        Assert.Null(gate.ApproveUserFileRecycle(UserFileRecycleSource.DuplicateFile, [t1]));
        Assert.True(gate.ProposeUserFileRecycle(UserFileRecycleSource.LargeFile, [t1]));
        var approved = gate.ApproveUserFileRecycle(UserFileRecycleSource.LargeFile, [t1]);
        Assert.NotNull(approved);
        Assert.Null(gate.ApproveUserFileRecycle(UserFileRecycleSource.LargeFile, [t1]));

        // Expiry invalidates pending proposal.
        Assert.True(gate.ProposeUserFileRecycle(UserFileRecycleSource.LargeFile, [t1]));
        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Null(gate.ApproveUserFileRecycle(UserFileRecycleSource.LargeFile, [t1]));

        // Duplicate group invariant: cannot delete all copies of a group.
        var dup1 = t1 with { DuplicateGroupId = "grp-1" };
        var dup2 = t2 with { DuplicateGroupId = "grp-1" };
        var totals = new Dictionary<string, int> { ["grp-1"] = 2 };
        Assert.False(gate.ProposeUserFileRecycle(UserFileRecycleSource.DuplicateFile, [dup1, dup2], totals));
        Assert.False(gate.ProposeUserFileRecycle(UserFileRecycleSource.DuplicateFile, [dup1], duplicateGroupTotalCounts: null));
        Assert.True(gate.ProposeUserFileRecycle(UserFileRecycleSource.DuplicateFile, [dup1], totals));
        Assert.NotNull(gate.ApproveUserFileRecycle(UserFileRecycleSource.DuplicateFile, [dup1]));
    }

    [Fact]
    public void UserFileRecycleEngine_VerifiesIdentityHardLinksSafetyAndLogsJournal()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "opcm-v03-m1-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var journalDir = Path.Combine(tempDir, "journal");
            var now = DateTime.UtcNow;
            var clock = new FakeClock(new DateTimeOffset(now, TimeSpan.Zero));
            var scope = CleanScope.OnlyUnder(tempDir, s => s);
            var journal = new OperationJournal(journalDir, scope: null);

            var okPath = Path.Combine(tempDir, "ok.iso");
            var hardLinkPath = Path.Combine(tempDir, "hl.iso");
            var changedPath = Path.Combine(tempDir, "changed.iso");
            var unsupportedPath = Path.Combine(tempDir, "nuke-refused.iso");
            var outsidePath = @"D:\Other\outside.iso";

            var reader = new FakeFileReader
            {
                Facts =
                {
                    [okPath] = new(new FileIdentity(1, 0, 10), 200_000_000, now, 1),
                    [hardLinkPath] = new(new FileIdentity(1, 0, 11), 300_000_000, now, 2),
                    [changedPath] = new(new FileIdentity(1, 0, 12), 150_000_001, now, 1),
                    [unsupportedPath] = new(new FileIdentity(1, 0, 13), 120_000_000, now, 1),
                    [outsidePath] = new(new FileIdentity(1, 0, 14), 100_000_000, now, 1),
                },
            };

            var mover = new FakeRecycleBinMover
            {
                UnsupportedPaths = { unsupportedPath },
            };

            var targets = new List<UserFileRecycleTarget>
            {
                new(okPath, new FileIdentity(1, 0, 10), 200_000_000, now),
                new(hardLinkPath, new FileIdentity(1, 0, 11), 300_000_000, now),
                new(changedPath, new FileIdentity(1, 0, 12), 150_000_000, now),
                new(unsupportedPath, new FileIdentity(1, 0, 13), 120_000_000, now),
                new(outsidePath, new FileIdentity(1, 0, 14), 100_000_000, now),
            };

            var gate = new ApprovalGate(clock);
            Assert.True(gate.ProposeUserFileRecycle(UserFileRecycleSource.LargeFile, targets));
            var approval = gate.ApproveUserFileRecycle(UserFileRecycleSource.LargeFile, targets)!;

            var engine = new UserFileRecycleEngine(reader, mover, journal, clock, scope);
            var summary = engine.Execute(approval, TestContext.Current.CancellationToken);

            Assert.Equal(500_000_000, summary.RecycledBytes);
            // Multi-link hard link does not immediately reclaim volume space.
            Assert.Equal(200_000_000, summary.EstimatedReclaimedBytes);
            Assert.Equal(2, mover.Recycled.Count);
            Assert.Contains(summary.Files, f => f.FullPath == changedPath && f.Reason == RecycleFileReason.Modified);
            Assert.Contains(summary.Files, f => f.FullPath == unsupportedPath && f.Reason == RecycleFileReason.RecycleBinUnsupported);
            Assert.Contains(summary.Files, f => f.FullPath == outsidePath && f.Reason == RecycleFileReason.ProtectedPath);

            // Replaying consumed approval must throw.
            Assert.Throws<InvalidOperationException>(() => engine.Execute(approval, TestContext.Current.CancellationToken));

            // History journal captures the recycle operation properly.
            var loadedOps = journal.LoadAll();
            var op = Assert.Single(loadedOps);
            Assert.Equal("recycle-largefile", op.PlanId);
            Assert.Equal(5, op.Items.Count);

            var history = new HistoryViewModel(new OverlayViewModel(), journal);
            var row = Assert.Single(history.Days.SelectMany(d => d));
            Assert.Equal(OpenPCManager.App.Loc.Get("History_RecycledLargeFiles"), row.Title);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void RecycleBinMover_RejectsUnsafePathsAndJunctions_WithoutTouchingRecycleBin()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "opcm-rbguard-" + Guid.NewGuid().ToString("N"));
        var realDir = Path.Combine(tempDir, "real");
        var junctionDir = Path.Combine(tempDir, "junction");
        try
        {
            Directory.CreateDirectory(realDir);
            var file = Path.Combine(realDir, "sample.bin");
            File.WriteAllBytes(file, [1, 2, 3, 4]);

            var mover = new RecycleBinMover(TestProtectedPrefixes);
            Assert.Equal(RecycleFileOutcome.Skipped, mover.TryMoveToRecycleBin(@"\\srv\share\a.bin", out var r1));
            Assert.Equal(RecycleFileReason.ProtectedPath, r1);
            Assert.Equal(RecycleFileOutcome.Skipped, mover.TryMoveToRecycleBin(@"C:\Windows\System32\cmd.exe", out var r2));
            Assert.Equal(RecycleFileReason.ProtectedPath, r2);
            Assert.Equal(RecycleFileOutcome.Skipped, mover.TryMoveToRecycleBin(Path.Combine(realDir, "missing.bin"), out var r3));
            Assert.Equal(RecycleFileReason.Missing, r3);

            using (var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionDir}\" \"{realDir}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            }))
            {
                Assert.NotNull(proc);
                proc.WaitForExit(5000);
                Assert.Equal(0, proc.ExitCode);
            }

            Assert.Equal(RecycleFileOutcome.Skipped, mover.TryMoveToRecycleBin(Path.Combine(junctionDir, "sample.bin"), out var r4));
            Assert.Equal(RecycleFileReason.ReparsePoint, r4);
            Assert.True(File.Exists(file));
        }
        finally
        {
            if (Directory.Exists(junctionDir))
            {
                Directory.Delete(junctionDir);
            }

            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LargeFilesViewModel_And_SpaceViewModel_TabsAndConfirmFlowWork()
    {
        var now = DateTimeOffset.UtcNow;
        var item1 = new LargeFileItem("uf-1", "movie.mp4", @"D:\Media\movie.mp4", @"D:\Media", 400_000_000, now, new(1, 0, 1), 1, LargeFileCategory.Video);
        var item2 = new LargeFileItem("uf-2", "archive.zip", @"D:\Backup\archive.zip", @"D:\Backup", 200_000_000, now, new(1, 0, 2), 1, LargeFileCategory.Archive);
        var snap = new LargeFileSnapshot(@"D:\", 100_000_000, now, now, SpaceScanStatus.Complete, [item1, item2], 2, 600_000_000, 0, 0, 0, 0, 0);

        var lfSession = new LargeFileSession((_, _, _, _) => snap);
        var spSession = new SpaceSession((root, _, _) => new SpaceSnapshot(root, now, now, SpaceScanStatus.Complete,
            new("D:\\", root, true, 0, 0, 0, []), [], 0, 0, 0, 0, 0));
        var overlay = new OverlayViewModel();
        var recycledPaths = new List<string>();
        var onRecycledCalled = false;

        var lfVm = new LargeFilesViewModel(
            lfSession,
            overlay,
            () => @"D:\",
            (approved, _, _) =>
            {
                recycledPaths.AddRange(approved.Targets.Select(t => t.FullPath));
                return new UserFileRecycleSummary(
                    Guid.NewGuid(), approved.Source, now, now, false,
                    approved.Targets.Select(t => new RecycleFileResult(t.FullPath, RecycleFileOutcome.Recycled, RecycleFileReason.None, t.ExpectedBytes, t.ExpectedBytes)).ToList(),
                    approved.Targets.Sum(t => t.ExpectedBytes), approved.Targets.Sum(t => t.ExpectedBytes), null, null);
            },
            onRecycled: () => onRecycledCalled = true);

        var spaceVm = new SpaceViewModel(spSession, [new("D:", @"D:\")], () => { }, largeFiles: lfVm);
        Assert.True(spaceVm.IsMapTab);
        spaceVm.SelectTabCommand.Execute(SpaceTab.LargeFiles);
        Assert.True(spaceVm.IsLargeFilesTab);

        await lfSession.StartAsync(@"D:\", 100_000_000);
        lfVm.Refresh();

        // Nothing is pre-selected.
        Assert.Equal(2, lfVm.Shown.Count);
        Assert.All(lfVm.Shown, r => Assert.False(r.IsChecked));
        Assert.False(lfVm.RecycleCommand.CanExecute(null));

        // Category and search filtering work.
        lfVm.SelectedCategory = LargeFileCategory.Video;
        Assert.Single(lfVm.Shown);
        lfVm.SelectedCategory = LargeFileCategory.All;
        lfVm.Search = "archive";
        Assert.Single(lfVm.Shown);
        lfVm.Search = "";

        // Must pass through Overlay confirmation before recycling.
        lfVm.Shown[0].IsChecked = true;
        Assert.True(lfVm.RecycleCommand.CanExecute(null));
        lfVm.RecycleCommand.Execute(null);
        Assert.True(overlay.IsOpen && overlay.IsConfirm);
        Assert.Empty(recycledPaths);

        await overlay.ConfirmCommand.ExecuteAsync(null);
        Assert.True(overlay.IsResult);
        Assert.Equal([item1.FullPath], recycledPaths);
        Assert.True(onRecycledCalled);
        lfVm.Refresh();
        Assert.Single(lfVm.Shown);
        Assert.Equal("archive.zip", lfVm.Shown[0].Title);
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class FakeFileReader : IFileReader
    {
        public Dictionary<string, RootState> Probes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, IReadOnlyList<DirectoryEntry>> Lists { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FileFacts> Facts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> LinkedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> DeniedDirs { get; } = new(StringComparer.OrdinalIgnoreCase);

        public RootState Probe(string directory) => Probes.GetValueOrDefault(directory, RootState.Missing);

        public IReadOnlyList<DirectoryEntry> List(string directory)
        {
            if (DeniedDirs.Contains(directory))
            {
                throw new UnauthorizedAccessException("denied");
            }

            return Lists.GetValueOrDefault(directory, []);
        }

        public FileFacts Identify(string file)
        {
            if (LinkedFiles.Contains(file))
            {
                throw new LinkedPathException(file);
            }

            if (!Facts.TryGetValue(file, out var facts))
            {
                throw new FileNotFoundException("missing", file);
            }

            return facts;
        }
    }

    private sealed class FakeRecycleBinMover : IRecycleBinMover
    {
        public HashSet<string> UnsupportedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Recycled { get; } = [];

        public RecycleFileOutcome TryMoveToRecycleBin(string fullPath, out RecycleFileReason reason)
        {
            if (UnsupportedPaths.Contains(fullPath))
            {
                reason = RecycleFileReason.RecycleBinUnsupported;
                return RecycleFileOutcome.Skipped;
            }

            Recycled.Add(fullPath);
            reason = RecycleFileReason.None;
            return RecycleFileOutcome.Recycled;
        }

        public bool IsProtectedUserFilePath(string fullPath) =>
            UserFileSafetyPolicy.IsProtectedPath(fullPath, TestProtectedPrefixes);

        public long? TryGetVolumeFreeBytes(string fullPath) => 10L * 1024 * 1024 * 1024;
        public bool HasReparsePointOnPath(string fullPath) => false;
        public bool IsCloudOnly(string fullPath) => false;
    }
}
