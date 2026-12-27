using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class StageV03M2Tests
{
    private static readonly string[] TestProtectedPrefixes =
    [
        @"C:\Windows",
        @"C:\Program Files",
        @"C:\ProgramData\openPCManager",
        @"C:\Users\alice\AppData\Local\Microsoft\Edge\User Data",
    ];

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    [Fact]
    public void DuplicateFileScanner_ThreeStagePipeline_FiltersUniquesPartialMismatchesAndMiddleChanges()
    {
        var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var root = @"D:\Scan";

        // 1. Unique size (never opened for content reading).
        var uniqueBytes = MakePattern(10_000, seed: 1);

        // 2. Same size, different head (eliminated in Stage 2: opened exactly once).
        var partialA = MakePattern(80_000, seed: 2);
        var partialB = (byte[])partialA.Clone();
        partialB[0] ^= 0xFF;

        // 3. Same size, identical head & tail (32 KB+), different middle (passes Stage 2, separated in Stage 3: opened twice).
        var midA = MakePattern(100_000, seed: 3);
        var midB = (byte[])midA.Clone();
        midB[50_000] ^= 0x5A;

        // 4. True duplicate pair (> 32 KB) with distinct names & timestamps.
        var dupLarge = MakePattern(120_000, seed: 4);

        // 5. True duplicate trio (<= 32 KB) for small-file branch & wasted-bytes sorting.
        var dupSmall = MakePattern(20_000, seed: 5);

        // 6. Zero-byte files must NEVER be matched even when MinBytes = 0.
        var emptyBytes = Array.Empty<byte>();

        var files = new Dictionary<string, (byte[] Data, FileFacts Facts)>(StringComparer.OrdinalIgnoreCase)
        {
            [$@"{root}\unique.bin"] = (uniqueBytes, new(new(1, 0, 1), uniqueBytes.Length, now, 1)),
            [$@"{root}\partialA.bin"] = (partialA, new(new(1, 0, 2), partialA.Length, now, 1)),
            [$@"{root}\partialB.bin"] = (partialB, new(new(1, 0, 3), partialB.Length, now, 1)),
            [$@"{root}\midA.bin"] = (midA, new(new(1, 0, 4), midA.Length, now, 1)),
            [$@"{root}\midB.bin"] = (midB, new(new(1, 0, 5), midB.Length, now, 1)),
            [$@"{root}\dupLarge_old.mp4"] = (dupLarge, new(new(1, 0, 6), dupLarge.Length, now.AddDays(-5), 1)),
            [$@"{root}\dupLarge_new.mp4"] = (dupLarge, new(new(1, 0, 7), dupLarge.Length, now.AddDays(-1), 1)),
            [$@"{root}\dupSmall_a.pdf"] = (dupSmall, new(new(1, 0, 8), dupSmall.Length, now.AddDays(-3), 1)),
            [$@"{root}\dupSmall_b.pdf"] = (dupSmall, new(new(1, 0, 9), dupSmall.Length, now.AddDays(-2), 1)),
            [$@"{root}\dupSmall_c.pdf"] = (dupSmall, new(new(1, 0, 10), dupSmall.Length, now.AddDays(-1), 1)),
            [$@"{root}\empty1.txt"] = (emptyBytes, new(new(1, 0, 11), 0, now, 1)),
            [$@"{root}\empty2.txt"] = (emptyBytes, new(new(1, 0, 12), 0, now, 1)),
        };

        var reader = new FakeFileReader
        {
            Entries =
            {
                [root] = files.Select(kvp => new DirectoryEntry(Path.GetFileName(kvp.Key), EntryKind.File, kvp.Value.Facts.ModifiedUtc)).ToList(),
            },
        };
        foreach (var (path, (_, facts)) in files)
        {
            reader.Facts[path] = facts;
        }

        var contentReader = new CountingContentReader(files.ToDictionary(k => k.Key, v => v.Value.Data, StringComparer.OrdinalIgnoreCase));
        var scanner = new DuplicateFileScanner(reader, contentReader, new FakeClock(new DateTimeOffset(now, TimeSpan.Zero)), TestProtectedPrefixes);
        var snap = scanner.Scan(root, new DuplicateFileScanOptions(MinBytes: 0), TestContext.Current.CancellationToken);

        Assert.Equal(SpaceScanStatus.Complete, snap.Status);
        Assert.Equal(1L, snap.MinBytes);
        Assert.Equal(2, snap.Groups.Count);
        Assert.Equal(2, snap.TotalGroupCount);
        Assert.Equal(5, snap.TotalDuplicateFileCount);
        Assert.Equal(dupLarge.Length + dupSmall.Length * 2L, snap.TotalWastedBytes);

        // Groups sorted by WastedBytes descending: large (120 KB wasted) before small (40 KB wasted).
        var gLarge = snap.Groups[0];
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(dupLarge)), gLarge.Sha256Hex);
        Assert.Equal(LargeFileCategory.Video, gLarge.Category);
        Assert.Equal([$@"{root}\dupLarge_old.mp4", $@"{root}\dupLarge_new.mp4"], gLarge.Files.Select(f => f.FullPath));

        var gSmall = snap.Groups[1];
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(dupSmall)), gSmall.Sha256Hex);
        Assert.Equal(LargeFileCategory.Document, gSmall.Category);
        Assert.Equal(3, gSmall.Files.Count);

        // Stage verification: unique opened 0 times; partial mismatch opened 1 time; middle mismatch & true dups opened 2 times.
        Assert.Equal(0, contentReader.OpenCount($@"{root}\unique.bin"));
        Assert.Equal(0, contentReader.OpenCount($@"{root}\empty1.txt"));
        Assert.Equal(1, contentReader.OpenCount($@"{root}\partialA.bin"));
        Assert.Equal(1, contentReader.OpenCount($@"{root}\partialB.bin"));
        Assert.Equal(2, contentReader.OpenCount($@"{root}\midA.bin"));
        Assert.Equal(2, contentReader.OpenCount($@"{root}\midB.bin"));
        Assert.Equal(2, contentReader.OpenCount($@"{root}\dupLarge_old.mp4"));
        Assert.Equal(2, contentReader.OpenCount($@"{root}\dupSmall_a.pdf"));
    }

    [Fact]
    public void DuplicateFileScanner_SkipsHardLinksProtectedLinksCloudChangedAndHandlesCancel()
    {
        var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var root = @"D:\Safe";
        var payload = MakePattern(40_000, seed: 9);

        var reader = new FakeFileReader
        {
            Entries =
            {
                [root] =
                [
                    new("real_a.bin", EntryKind.File, now),
                    new("real_hardlink.bin", EntryKind.File, now),
                    new("cloud.bin", EntryKind.CloudOnly, now),
                    new("link_dir", EntryKind.ReparsePoint, now),
                    new("link_swap.bin", EntryKind.File, now),
                    new("cloud_swap.bin", EntryKind.File, now),
                    new("trunc_s2.bin", EntryKind.File, now),
                    new("grow_s3_a.bin", EntryKind.File, now),
                    new("grow_s3_b.bin", EntryKind.File, now),
                    new(".git", EntryKind.Directory, now),
                ],
            },
            Facts =
            {
                [$@"{root}\real_a.bin"] = new(new(1, 0, 100), payload.Length, now, 2),
                [$@"{root}\real_hardlink.bin"] = new(new(1, 0, 100), payload.Length, now, 2),
                [$@"{root}\cloud_swap.bin"] = new(new(1, 0, 101), payload.Length, now, 1),
                [$@"{root}\trunc_s2.bin"] = new(new(1, 0, 102), payload.Length, now, 1),
                [$@"{root}\grow_s3_a.bin"] = new(new(1, 0, 103), payload.Length, now, 1),
                [$@"{root}\grow_s3_b.bin"] = new(new(1, 0, 104), payload.Length, now, 1),
            },
            LinkedPaths = { $@"{root}\link_swap.bin" },
        };

        var dataMap = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            [$@"{root}\real_a.bin"] = MakePattern(payload.Length, seed: 19),
            [$@"{root}\trunc_s2.bin"] = payload[..100], // truncated before Stage 2 read completes
            [$@"{root}\grow_s3_a.bin"] = payload,
            [$@"{root}\grow_s3_b.bin"] = payload,
        };
        var contentReader = new CountingContentReader(dataMap)
        {
            SkipMap = { [$@"{root}\cloud_swap.bin"] = DuplicateSkipReason.CloudOnly },
            Stage3Override = path => path.EndsWith("grow_s3_b.bin", StringComparison.OrdinalIgnoreCase)
                ? [.. payload, 0x42] // grew during Stage 3 read
                : null,
        };

        var scanner = new DuplicateFileScanner(reader, contentReader, new FakeClock(new DateTimeOffset(now, TimeSpan.Zero)), TestProtectedPrefixes);
        var snap = scanner.Scan(root, new DuplicateFileScanOptions(MinBytes: 1024), TestContext.Current.CancellationToken);

        Assert.Equal(SpaceScanStatus.Complete, snap.Status);
        Assert.Empty(snap.Groups);
        Assert.Equal(1, snap.HardLinkDuplicates);
        Assert.Equal(1, snap.SkippedProtectedDirs);
        Assert.Equal(2, snap.SkippedLinks); // link_dir + link_swap.bin
        Assert.Equal(2, snap.SkippedCloudOnly); // cloud.bin + cloud_swap.bin
        Assert.Equal(2, snap.SkippedChanged); // trunc_s2.bin + grow_s3_b.bin

        // Cancellation returns Cancelled status.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = scanner.Scan(root, new DuplicateFileScanOptions(MinBytes: 1024), cts.Token);
        Assert.Equal(SpaceScanStatus.Cancelled, cancelled.Status);
    }

    [Fact]
    public void RealFileReader_VerifiesHandlesExcludesHardLinksSkipsJunctionsAndFindsDuplicates()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "opcm-v03-m2-real-" + Guid.NewGuid().ToString("N"));
        var junctionDir = Path.Combine(tempDir, "junction_to_data");
        try
        {
            var dataDir = Path.Combine(tempDir, "data");
            Directory.CreateDirectory(dataDir);

            var dupContent = MakePattern(96_000, seed: 77);
            var diffMidContent = (byte[])dupContent.Clone();
            diffMidContent[48_000] ^= 0x33;

            var fileA = Path.Combine(dataDir, "clip_a.mp4");
            var fileB = Path.Combine(dataDir, "clip_b.mp4");
            var fileDiffMid = Path.Combine(dataDir, "clip_diffmid.mp4");
            var hardLink = Path.Combine(dataDir, "clip_hardlink.mp4");

            File.WriteAllBytes(fileA, dupContent);
            File.WriteAllBytes(fileB, dupContent);
            File.WriteAllBytes(fileDiffMid, diffMidContent);
            File.SetLastWriteTimeUtc(fileA, new DateTime(2026, 1, 10, 8, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(fileB, new DateTime(2026, 2, 10, 8, 0, 0, DateTimeKind.Utc));

            var hlCreated = CreateHardLinkW(hardLink, fileA, IntPtr.Zero);
            Assert.True(hlCreated, $"CreateHardLinkW failed: {Marshal.GetLastWin32Error()}");

            using (var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionDir}\" \"{dataDir}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            }))
            {
                Assert.NotNull(proc);
                proc.WaitForExit(5000);
                Assert.Equal(0, proc.ExitCode);
            }

            var reader = new FileReader();

            // Direct handle-verification check: modified FileFacts must be rejected.
            var realFacts = reader.Identify(fileA);
            var wrongSizeFacts = realFacts with { Bytes = realFacts.Bytes + 1 };
            Assert.Null(reader.TryOpenVerifiedRead(fileA, wrongSizeFacts, out var skipReason));
            Assert.Equal(DuplicateSkipReason.Changed, skipReason);

            var scanner = new DuplicateFileScanner(reader, reader, TimeProvider.System, TestProtectedPrefixes);
            var snap = scanner.Scan(tempDir, new DuplicateFileScanOptions(MinBytes: 1024), TestContext.Current.CancellationToken);

            Assert.Equal(SpaceScanStatus.Complete, snap.Status);
            Assert.Equal(1, snap.SkippedLinks); // junction_to_data
            Assert.Equal(1, snap.HardLinkDuplicates); // clip_hardlink.mp4 shares FileIdentity with clip_a.mp4

            var group = Assert.Single(snap.Groups);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(dupContent)), group.Sha256Hex);
            Assert.Equal(2, group.Files.Count);
            Assert.Equal([fileA, fileB], group.Files.Select(f => f.FullPath));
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
    public async Task DuplicateSelectionPolicy_ViewModel_Overlay_Engine_And_Session_EnforceKeepOne()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "opcm-v03-m2-e2e-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var journalDir = Path.Combine(tempDir, "journal");
            var now = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
            var clock = new FakeClock(new DateTimeOffset(now, TimeSpan.Zero));
            var scope = CleanScope.OnlyUnder(tempDir, s => s);
            var journal = new OperationJournal(journalDir, scope: null);

            var g1Old = Path.Combine(tempDir, "movie_old.mp4");
            var g1New = Path.Combine(tempDir, "movie_new.mp4");
            var g2Old = Path.Combine(tempDir, "archive_1.7z");
            var g2Mid = Path.Combine(tempDir, "archive_2.7z");
            var g2New = Path.Combine(tempDir, "archive_3.7z");

            var f1Old = new DuplicateFileItem(UserFileSafetyPolicy.MakeFileId(g1Old), "movie_old.mp4", g1Old, tempDir, 2_000_000, now.AddDays(-10), new(1, 0, 1), 1, LargeFileCategory.Video);
            var f1New = new DuplicateFileItem(UserFileSafetyPolicy.MakeFileId(g1New), "movie_new.mp4", g1New, tempDir, 2_000_000, now.AddDays(-1), new(1, 0, 2), 1, LargeFileCategory.Video);
            var f2Old = new DuplicateFileItem(UserFileSafetyPolicy.MakeFileId(g2Old), "archive_1.7z", g2Old, tempDir, 1_000_000, now.AddDays(-9), new(1, 0, 3), 1, LargeFileCategory.Archive);
            var f2Mid = new DuplicateFileItem(UserFileSafetyPolicy.MakeFileId(g2Mid), "archive_2.7z", g2Mid, tempDir, 1_000_000, now.AddDays(-5), new(1, 0, 4), 1, LargeFileCategory.Archive);
            var f2New = new DuplicateFileItem(UserFileSafetyPolicy.MakeFileId(g2New), "archive_3.7z", g2New, tempDir, 1_000_000, now.AddDays(-1), new(1, 0, 5), 1, LargeFileCategory.Archive);

            var g1 = new DuplicateGroup("dup-g1", new string('a', 64), 2_000_000, LargeFileCategory.Video, [f1Old, f1New]);
            var g2 = new DuplicateGroup("dup-g2", new string('b', 64), 1_000_000, LargeFileCategory.Archive, [f2Old, f2Mid, f2New]);
            var snap = new DuplicateFileSnapshot(tempDir, 1024, clock.GetUtcNow(), clock.GetUtcNow(), SpaceScanStatus.Complete,
                [g1, g2], 2, 5, 4_000_000, 0, 0, 0, 0, 0, 0);

            // Policy quick-select checks.
            var keepOldest = DuplicateSelectionPolicy.SelectKeepOldest(snap.Groups);
            Assert.Equal(3, keepOldest.Count);
            Assert.DoesNotContain(g1Old, keepOldest);
            Assert.DoesNotContain(g2Old, keepOldest);
            Assert.Contains(g1New, keepOldest);

            var keepNewest = DuplicateSelectionPolicy.SelectKeepNewest(snap.Groups);
            Assert.Equal(3, keepNewest.Count);
            Assert.DoesNotContain(g1New, keepNewest);
            Assert.DoesNotContain(g2New, keepNewest);
            Assert.Contains(g1Old, keepNewest);

            // Selecting all copies in g1 must fail policy and ApprovalGate.
            var allG1 = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { g1Old, g1New };
            Assert.False(DuplicateSelectionPolicy.ValidateSelection(snap, allG1, out var invalid));
            Assert.Equal(["dup-g1"], invalid);
            Assert.False(DuplicateSelectionPolicy.TryBuildRecycleTargets(snap, allG1, out _, out _));

            // Unknown path fails closed.
            var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(tempDir, "ghost.bin") };
            Assert.False(DuplicateSelectionPolicy.TryBuildRecycleTargets(snap, unknown, out _, out _));

            var reader = new FakeFileReader
            {
                Facts =
                {
                    [g1Old] = new(f1Old.Identity, f1Old.Bytes, f1Old.ModifiedUtc.UtcDateTime, 1),
                    [g1New] = new(f1New.Identity, f1New.Bytes, f1New.ModifiedUtc.UtcDateTime, 1),
                    [g2Old] = new(f2Old.Identity, f2Old.Bytes, f2Old.ModifiedUtc.UtcDateTime, 1),
                    [g2Mid] = new(f2Mid.Identity, f2Mid.Bytes, f2Mid.ModifiedUtc.UtcDateTime, 1),
                    [g2New] = new(f2New.Identity, f2New.Bytes, f2New.ModifiedUtc.UtcDateTime, 1),
                },
            };
            var mover = new FakeRecycleBinMover();
            var engine = new UserFileRecycleEngine(reader, mover, journal, clock, scope);

            var dupSession = new DuplicateFileSession((_, _, _, _) => snap);
            var spSession = new SpaceSession((root, _, _) => new SpaceSnapshot(root, clock.GetUtcNow(), clock.GetUtcNow(), SpaceScanStatus.Complete,
                new("Test", root, true, 0, 0, 0, []), [], 0, 0, 0, 0, 0));
            var overlay = new OverlayViewModel();
            var onRecycledCalled = false;

            var dupVm = new DuplicateFilesViewModel(
                dupSession,
                overlay,
                () => tempDir,
                (approval, ct, progress) => engine.Execute(approval, ct, progress),
                onRecycled: () => onRecycledCalled = true);
            var spaceVm = new SpaceViewModel(spSession, [new("Test", tempDir)], () => { }, duplicates: dupVm);

            spaceVm.SelectTabCommand.Execute(SpaceTab.Duplicates);
            Assert.True(spaceVm.IsDuplicatesTab);

            await dupSession.StartAsync(tempDir, 1024);
            dupVm.Refresh();

            // Nothing starts checked.
            Assert.Equal(2, dupVm.Shown.Count);
            Assert.All(dupVm.Shown.SelectMany(g => g.Rows), r => Assert.False(r.IsChecked));
            Assert.False(dupVm.RecycleCommand.CanExecute(null));

            // Checking every copy in group 1 shows violation warning and disables RecycleCommand.
            dupVm.Shown[0].Rows[0].IsChecked = true;
            dupVm.Shown[0].Rows[1].IsChecked = true;
            Assert.True(dupVm.HasInvalidGroups);
            Assert.Equal(1, dupVm.InvalidGroupCount);
            Assert.False(dupVm.RecycleCommand.CanExecute(null));

            // KeepOldest leaves oldest unchecked in both groups and marks them as kept.
            dupVm.KeepOldestCommand.Execute(null);
            Assert.False(dupVm.HasInvalidGroups);
            Assert.False(dupVm.Shown[0].Rows[0].IsChecked);
            Assert.True(dupVm.Shown[0].Rows[0].IsMarkedKept);
            Assert.True(dupVm.Shown[0].Rows[1].IsChecked);
            Assert.True(dupVm.RecycleCommand.CanExecute(null));

            // Recycle goes through Overlay confirmation with Duplicates_ConfirmRecycleNote.
            dupVm.RecycleCommand.Execute(null);
            Assert.True(overlay.IsOpen && overlay.IsConfirm);
            Assert.Equal(OpenPCManager.App.Loc.Get("Duplicates_ConfirmRecycleNote"), overlay.Note);
            Assert.Empty(mover.Recycled);

            await overlay.ConfirmCommand.ExecuteAsync(null);
            Assert.True(overlay.IsResult);
            Assert.True(onRecycledCalled);

            // Exactly the 3 non-oldest copies were recycled; oldest copies remain untouched.
            Assert.Equal(3, mover.Recycled.Count);
            Assert.DoesNotContain(g1Old, mover.Recycled);
            Assert.DoesNotContain(g2Old, mover.Recycled);
            Assert.Contains(g1New, mover.Recycled);
            Assert.Contains(g2Mid, mover.Recycled);
            Assert.Contains(g2New, mover.Recycled);

            // Session dropped both groups because each now has only 1 remaining copy.
            Assert.Empty(dupSession.Snapshot!.Groups);
            Assert.Equal(0, dupSession.Snapshot.TotalGroupCount);
            Assert.Equal(0, dupSession.Snapshot.TotalWastedBytes);

            // RemoveRecycled shrinks a 3-copy group down to 2 copies cleanly.
            var snap3 = snap with { Groups = [g2], TotalGroupCount = 1, TotalDuplicateFileCount = 3, TotalWastedBytes = 2_000_000 };
            var session3 = new DuplicateFileSession((_, _, _, _) => snap3);
            await session3.StartAsync(tempDir, 1024);
            session3.RemoveRecycled(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { g2New });
            var remainingGroup = Assert.Single(session3.Snapshot!.Groups);
            Assert.Equal(2, remainingGroup.Files.Count);
            Assert.Equal(1_000_000, session3.Snapshot.TotalWastedBytes);

            // History journal records recycle-duplicatefile properly.
            var op = Assert.Single(journal.LoadAll());
            Assert.Equal("recycle-duplicatefile", op.PlanId);
            var history = new HistoryViewModel(new OverlayViewModel(), journal);
            var historyRow = Assert.Single(history.Days.SelectMany(d => d));
            Assert.Equal(OpenPCManager.App.Loc.Get("History_RecycledDuplicates"), historyRow.Title);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static byte[] MakePattern(int length, int seed)
    {
        var data = new byte[length];
        var rng = new Random(seed);
        rng.NextBytes(data);
        return data;
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeFileReader : IFileReader
    {
        public Dictionary<string, List<DirectoryEntry>> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FileFacts> Facts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> LinkedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public RootState Probe(string directory) => Entries.ContainsKey(directory) ? RootState.Directory : RootState.Missing;

        public IReadOnlyList<DirectoryEntry> List(string directory) =>
            Entries.TryGetValue(directory, out var list) ? list : throw new DirectoryNotFoundException(directory);

        public FileFacts Identify(string file)
        {
            if (LinkedPaths.Contains(file))
            {
                throw new LinkedPathException(file);
            }

            return Facts.TryGetValue(file, out var facts) ? facts : throw new FileNotFoundException("missing", file);
        }
    }

    private sealed class CountingContentReader(Dictionary<string, byte[]> files) : IFileContentReader
    {
        private readonly Dictionary<string, int> _opens = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, DuplicateSkipReason> SkipMap { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Func<string, byte[]?>? Stage3Override { get; init; }

        public int OpenCount(string path) => _opens.GetValueOrDefault(path);

        public Stream? TryOpenVerifiedRead(string fullPath, FileFacts expectedFacts, out DuplicateSkipReason skipReason)
        {
            var count = _opens.GetValueOrDefault(fullPath) + 1;
            _opens[fullPath] = count;

            if (SkipMap.TryGetValue(fullPath, out skipReason))
            {
                return null;
            }

            if (!files.TryGetValue(fullPath, out var bytes))
            {
                skipReason = DuplicateSkipReason.Changed;
                return null;
            }

            if (count >= 2 && Stage3Override?.Invoke(fullPath) is { } overrideBytes)
            {
                bytes = overrideBytes;
            }

            skipReason = DuplicateSkipReason.None;
            return new MemoryStream(bytes, writable: false);
        }
    }

    private sealed class FakeRecycleBinMover : IRecycleBinMover
    {
        public List<string> Recycled { get; } = [];

        public RecycleFileOutcome TryMoveToRecycleBin(string fullPath, out RecycleFileReason reason)
        {
            Recycled.Add(fullPath);
            reason = RecycleFileReason.None;
            return RecycleFileOutcome.Recycled;
        }

        public bool IsProtectedUserFilePath(string fullPath) => UserFileSafetyPolicy.IsProtectedPath(fullPath, TestProtectedPrefixes);
        public long? TryGetVolumeFreeBytes(string fullPath) => 10_000_000_000;
        public bool HasReparsePointOnPath(string fullPath) => false;
        public bool IsCloudOnly(string fullPath) => false;
    }
}
