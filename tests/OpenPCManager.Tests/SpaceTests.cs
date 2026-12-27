using System.Diagnostics;
using System.Windows.Media;
using OpenPCManager.App;
using OpenPCManager.App.Controls;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class SpaceTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-space-");
    private readonly List<string> _junctions = [];

    public void Dispose()
    {
        foreach (var junction in _junctions)
        {
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction);
            }
        }

        if (_root.Exists)
        {
            _root.Delete(recursive: true);
        }
    }

    private string Write(string relative, int bytes)
    {
        var path = Path.Combine(_root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static void HardLink(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var start = new ProcessStartInfo("cmd.exe") { CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "/c", "mklink", "/H", link, target })
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private void Junction(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var start = new ProcessStartInfo("cmd.exe") { CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "/c", "mklink", "/J", link, target })
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        _junctions.Add(link);
    }

    private sealed class StubReader(
        Func<string, RootState>? probe = null,
        Func<string, IReadOnlyList<DirectoryEntry>>? list = null,
        Func<string, FileFacts>? identify = null) : IFileReader
    {
        public RootState Probe(string directory) => probe?.Invoke(directory) ?? RootState.Directory;
        public IReadOnlyList<DirectoryEntry> List(string directory) => list?.Invoke(directory) ?? [];
        public FileFacts Identify(string file) => identify?.Invoke(file) ?? throw new FileNotFoundException(file);
    }

    private sealed class StubSecurityReader : ISecurityReader
    {
        public SecurityFacts Read() => new();
    }

    private sealed class StubSystemMeter : ISystemMeter
    {
        public ResourceSample Sample() => new(0, 1, 2, 1, 2, 0, 0);
    }

    [Fact]
    public void SpaceScanner_Computes_Recursive_Sizes_And_Rolls_Up_Direct_Files_Over_Limit()
    {
        var scanDir = Path.Combine(_root.FullName, "tree");
        Write(@"tree\big\a.bin", 4000);
        Write(@"tree\big\b.bin", 2000);
        for (var i = 1; i <= 15; i++)
        {
            Write($@"tree\f{i:D2}.dat", i * 100);
        }

        var snap = new SpaceScanner(new FileReader(), TimeProvider.System).Scan(scanDir, TestContext.Current.CancellationToken);

        Assert.Equal(SpaceScanStatus.Complete, snap.Status);
        var expectedDirect = Enumerable.Range(1, 15).Sum(i => i * 100L);
        Assert.Equal(6000 + expectedDirect, snap.Root.Bytes);
        Assert.Equal(17, snap.Root.FileCount);
        Assert.Equal(1, snap.Root.FolderCount);

        // 1 folder ("big") + 12 direct files + 1 aggregate node for the smallest 3 files (100+200+300=600).
        Assert.Equal(14, snap.Root.Children.Count);
        Assert.Equal("big", snap.Root.Children[0].Name);
        var agg = Assert.Single(snap.Root.Children, c => c.IsAggregateFiles);
        Assert.Equal(3, agg.FileCount);
        Assert.Equal(600, agg.Bytes);
    }

    [Fact]
    public void SpaceScanner_Deduplicates_Real_Hard_Links()
    {
        var scanDir = Path.Combine(_root.FullName, "hardlinks");
        var first = Write(@"hardlinks\a\file.bin", 2 * 1024 * 1024);
        HardLink(Path.Combine(scanDir, @"b\file-copy.bin"), first);

        var snap = new SpaceScanner(new FileReader(), TimeProvider.System).Scan(scanDir, TestContext.Current.CancellationToken);

        Assert.Equal(SpaceScanStatus.Complete, snap.Status);
        Assert.Equal(2L * 1024 * 1024, snap.Root.Bytes);
        Assert.Equal(1, snap.Root.FileCount);
        Assert.Equal(1, snap.HardLinkDuplicates);
        Assert.Equal(2L * 1024 * 1024, snap.HardLinkSavedBytes);
    }

    [Fact]
    public void SpaceScanner_Does_Not_Follow_Junctions()
    {
        var scanDir = Path.Combine(_root.FullName, "jroot");
        var outside = Path.Combine(_root.FullName, "outside");
        Write(@"jroot\real\data.bin", 1024);
        Write(@"outside\secret.bin", 99999);
        Junction(Path.Combine(scanDir, "linked"), outside);

        var snap = new SpaceScanner(new FileReader(), TimeProvider.System).Scan(scanDir, TestContext.Current.CancellationToken);

        Assert.Equal(SpaceScanStatus.Complete, snap.Status);
        Assert.Equal(1024, snap.Root.Bytes);
        Assert.Equal(1, snap.Root.FileCount);
        Assert.True(snap.SkippedLinks >= 1);
    }

    [Fact]
    public void SpaceScanner_Skips_CloudOnly_Entries_Without_Calling_Identify()
    {
        var identifyCalls = new List<string>();
        var reader = new StubReader(
            list: _ =>
            [
                new DirectoryEntry("online.docx", EntryKind.CloudOnly, DateTime.UtcNow),
                new DirectoryEntry("local.bin", EntryKind.File, DateTime.UtcNow),
            ],
            identify: file =>
            {
                identifyCalls.Add(file);
                return new FileFacts(new FileIdentity(1, 1, 1), 512, DateTime.UtcNow, 1);
            });

        var snap = new SpaceScanner(reader, TimeProvider.System).Scan(@"C:\FakeCloud", TestContext.Current.CancellationToken);

        Assert.Equal(SpaceScanStatus.Complete, snap.Status);
        Assert.Equal(1, snap.SkippedCloudOnly);
        Assert.Equal(512, snap.Root.Bytes);
        Assert.Single(identifyCalls);
        Assert.DoesNotContain(identifyCalls, p => p.EndsWith("online.docx", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SpaceScanner_Handles_LinkedPathException_And_AccessDenied_Gracefully()
    {
        var reader = new StubReader(
            list: dir =>
            {
                if (dir.EndsWith("locked", StringComparison.OrdinalIgnoreCase))
                {
                    throw new UnauthorizedAccessException("Denied");
                }

                if (dir.EndsWith("ok", StringComparison.OrdinalIgnoreCase))
                {
                    return
                    [
                        new DirectoryEntry("swapped.bin", EntryKind.File, DateTime.UtcNow),
                        new DirectoryEntry("good.bin", EntryKind.File, DateTime.UtcNow),
                    ];
                }

                return
                [
                    new DirectoryEntry("locked", EntryKind.Directory, DateTime.UtcNow),
                    new DirectoryEntry("ok", EntryKind.Directory, DateTime.UtcNow),
                ];
            },
            identify: file => file.EndsWith("swapped.bin", StringComparison.OrdinalIgnoreCase)
                ? throw new LinkedPathException(file)
                : new FileFacts(new FileIdentity(1, 2, 3), 2048, DateTime.UtcNow, 1));

        var snap = new SpaceScanner(reader, TimeProvider.System).Scan(@"C:\Mixed", TestContext.Current.CancellationToken);

        Assert.Equal(SpaceScanStatus.Partial, snap.Status);
        Assert.Equal(1, snap.SkippedInaccessible);
        Assert.Equal(1, snap.SkippedLinks);
        Assert.Equal(2048, snap.Root.Bytes);
    }

    [Fact]
    public void SpaceScanner_Honors_Cancellation_And_MaxDepth()
    {
        var cancelled = new SpaceScanner(new StubReader(), TimeProvider.System)
            .Scan(@"C:\Any", new CancellationToken(canceled: true));
        Assert.Equal(SpaceScanStatus.Cancelled, cancelled.Status);

        var deepReader = new StubReader(
            list: dir =>
            {
                var depth = dir.Count(c => c == '\\') - 1;
                return depth < 70 ? [new DirectoryEntry("sub", EntryKind.Directory, DateTime.UtcNow)] : [];
            });

        var deepSnap = new SpaceScanner(deepReader, TimeProvider.System).Scan(@"C:\Deep", TestContext.Current.CancellationToken);
        Assert.Equal(SpaceScanStatus.Partial, deepSnap.Status);
        Assert.True(deepSnap.SkippedInaccessible >= 1);
    }

    [Fact]
    public void SpaceScanner_TopFolders_Skips_SingleChild_Wrappers_And_FindPath_Works()
    {
        var scanDir = Path.Combine(_root.FullName, "wrap");
        Write(@"wrap\outer\onlychild\leaf.bin", 5000);
        Write(@"wrap\multi\a\one.bin", 3000);
        Write(@"wrap\multi\b\two.bin", 2500);

        var snap = new SpaceScanner(new FileReader(), TimeProvider.System).Scan(scanDir, TestContext.Current.CancellationToken);
        var paths = snap.TopFolders.Select(f => Path.GetRelativePath(scanDir, f.FullPath)).ToList();

        Assert.Contains("outer", paths);
        Assert.Contains(@"outer\onlychild", paths);
        Assert.Contains("multi", paths);
        Assert.Contains(@"multi\a", paths);
        Assert.Contains(@"multi\b", paths);
        Assert.Equal(paths.OrderByDescending(p => snap.TopFolders.Single(f => Path.GetRelativePath(scanDir, f.FullPath) == p).Bytes), paths);

        // Add a deeper single-child wrapper to verify depth > 1 wrapper skipping.
        Write(@"wrap\outer2\mid\end\file.bin", 4000);
        var snap2 = new SpaceScanner(new FileReader(), TimeProvider.System).Scan(scanDir, TestContext.Current.CancellationToken);
        var paths2 = snap2.TopFolders.Select(f => Path.GetRelativePath(scanDir, f.FullPath)).ToList();
        Assert.DoesNotContain(@"outer2\mid", paths2);
        Assert.Contains(@"outer2\mid\end", paths2);

        var chain = SpaceScanner.FindPath(snap2.Root, Path.Combine(scanDir, @"outer2\mid\end"));
        Assert.NotNull(chain);
        Assert.Equal(["wrap", "outer2", "mid", "end"], chain.Select(n => n.Name));
    }

    [Fact]
    public void FileReader_Probe_Accepts_Volume_Root()
    {
        var volumeRoot = Path.GetPathRoot(Environment.SystemDirectory)!;
        Assert.Equal(RootState.Directory, new FileReader().Probe(volumeRoot));
    }

    [Fact]
    public void TreemapLayout_Handles_Empty_Single_Skewed_And_Aggregation()
    {
        Assert.Empty(TreemapLayout.Compute([], 800, 400));
        Assert.Empty(TreemapLayout.Compute([new("zero", @"C:\z", 0, false, false, null)], 800, 400));
        Assert.Empty(TreemapLayout.Compute([new("a", @"C:\a", 10, false, false, null)], 0, 400));
        Assert.Empty(TreemapLayout.Compute([new("a", @"C:\a", 10, false, false, null)], double.NaN, 400));

        var single = Assert.Single(TreemapLayout.Compute([new("only", @"C:\only", 100, true, false, null)], 800, 400));
        Assert.Equal(0, single.X, 4);
        Assert.Equal(0, single.Y, 4);
        Assert.Equal(800, single.Width, 4);
        Assert.Equal(400, single.Height, 4);

        var skewed = new List<TreemapInput>
        {
            new("huge", @"C:\h", 10000, true, false, null),
            new("mid1", @"C:\m1", 500, true, false, null),
            new("mid2", @"C:\m2", 300, true, false, null),
            new("tiny1", @"C:\t1", 1, false, false, null),
            new("tiny2", @"C:\t2", 1, false, false, null),
        };
        const double W = 900, H = 340;
        var rects = TreemapLayout.Compute(skewed, W, H);
        Assert.Equal(skewed.Count, rects.Count);
        Assert.All(rects, r =>
        {
            Assert.True(double.IsFinite(r.X) && double.IsFinite(r.Y) && double.IsFinite(r.Width) && double.IsFinite(r.Height));
            Assert.True(r.X >= -1e-6 && r.Y >= -1e-6 && r.Width >= 0 && r.Height >= 0);
            Assert.True(r.X + r.Width <= W + 1e-6 && r.Y + r.Height <= H + 1e-6);
        });
        Assert.Equal(W * H, rects.Sum(r => r.Width * r.Height), 3);

        // Pairwise non-overlapping.
        for (var i = 0; i < rects.Count; i++)
        {
            for (var j = i + 1; j < rects.Count; j++)
            {
                var a = rects[i];
                var b = rects[j];
                var overlapX = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
                var overlapY = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
                Assert.True(overlapX <= 1e-6 || overlapY <= 1e-6, $"Tiles {i} and {j} overlap");
            }
        }

        // Aggregation when exceeding maxTiles.
        var many = Enumerable.Range(1, 20)
            .Select(i => new TreemapInput($"f{i}", $@"C:\f{i}", i * 10, false, false, null))
            .ToList();
        var capped = TreemapLayout.Compute(many, 800, 400, maxTiles: 5);
        Assert.Equal(5, capped.Count);
        Assert.Contains(capped, r => r.IsAggregate);
        Assert.Equal(800 * 400, capped.Sum(r => r.Width * r.Height), 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TreemapControl_Tile_Colors_Meet_WCAG_AA_Contrast(bool dark)
    {
        var ink = Palette.Get("Ink", dark);
        for (var i = 0; i < 8; i++)
        {
            var (fill, _) = TreemapControl.TileColor(i, dark);
            Assert.True(Contrast(ink, fill) >= 4.5, $"Tile {i} dark={dark} contrast below 4.5");
        }
    }

    [Fact]
    public async Task SpaceViewModel_And_MainViewModel_Navigation_Work_EndToEnd()
    {
        Loc.Apply("en");
        var scanDir = Path.Combine(_root.FullName, "vm");
        Write(@"vm\alpha\sub\big.bin", 6000);
        Write(@"vm\beta\small.bin", 1000);

        var cleanupOpened = false;
        string? revealed = null;
        var spaceSession = new SpaceSession((root, progress, cancel) =>
            new SpaceScanner(new FileReader(), TimeProvider.System).Scan(root, cancel, progress));
        var scanSession = new ScanSession((_, _) =>
            new ScanSnapshot(Guid.NewGuid(), DateTimeOffset.UtcNow, "u", "v4", ScanStatus.Complete, [], []));
        var main = new MainViewModel(
            HealthSnapshot.Sample,
            new AppSettings { Shell = ShellMode.Simple },
            () => { },
            Page.Space,
            new StubSecurityReader(),
            new StubSystemMeter(),
            scanSession,
            spaceSession: spaceSession,
            spaceRoots: [new("Test", scanDir)],
            revealFolder: p => revealed = p);
        try
        {
            Assert.True(main.IsSpace);
            Assert.True(main.ShowsThisPc);
            Assert.True(main.Space.IsIdle);

            await main.Space.StartCommand.ExecuteAsync(null);
            Assert.True(main.Space.HasResult);
            Assert.Equal(7000, main.Space.Session.Snapshot!.Root.Bytes);

            var alpha = main.Space.CurrentChildren.Single(c => c.Name == "alpha");
            main.Space.DrillDownCommand.Execute(alpha);
            Assert.Equal("alpha", main.Space.CurrentNode!.Name);
            Assert.True(main.Space.CanGoUp);

            main.Space.RevealCommand.Execute(null);
            Assert.Equal(alpha.FullPath, revealed);

            main.Space.GoUpCommand.Execute(null);
            Assert.Equal("vm", main.Space.CurrentNode!.Name);
            Assert.False(main.Space.CanGoUp);

            var subRank = main.Space.TopFolders.Single(f => f.Name == "sub");
            main.Space.JumpToFolderCommand.Execute(subRank);
            Assert.Equal(["vm", "alpha", "sub"], main.Space.Breadcrumbs.Select(b => b.Label));

            main.Space.NavigateBreadcrumbCommand.Execute(main.Space.Breadcrumbs[0]);
            Assert.Equal("vm", main.Space.CurrentNode!.Name);

            var spaceNav = main.Modules.Single(m => m.Page == Page.Space);
            Assert.Equal(Loc.Format("Status_SpaceScanned", OpenPCManager.App.ViewModels.Text.Size(7000)), spaceNav.Status);

            var vm = new SpaceViewModel(spaceSession, [new("Test", scanDir)], () => cleanupOpened = true);
            vm.OpenCleanupCommand.Execute(null);
            Assert.True(cleanupOpened);

            // Empty folder -> IsEmpty; missing folder -> IsFailed.
            var emptyDir = Path.Combine(_root.FullName, "empty");
            Directory.CreateDirectory(emptyDir);
            await spaceSession.StartAsync(emptyDir);
            Assert.True(main.Space.IsEmpty);
            Assert.False(main.Space.HasResult);

            await spaceSession.StartAsync(Path.Combine(_root.FullName, "does-not-exist"));
            Assert.True(main.Space.IsFailed);

            main.Detach();
        }
        finally
        {
            main.Detach();
        }
    }

    private static double Contrast(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Linear(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }
}
