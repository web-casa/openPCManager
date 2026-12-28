using System.Buffers.Binary;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class Wave2SpaceMediaTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-wave2-wa-");

    private static readonly CustomCacheRuleEnvironment SyntheticEnv = new(
        SystemRoot: @"C:\Windows",
        ProgramFiles: @"C:\Program Files",
        ProgramFilesX86: @"C:\Program Files (x86)",
        ProgramData: @"C:\ProgramData",
        UserProfile: @"C:\Users\TestUser",
        LocalAppData: @"C:\Users\TestUser\AppData\Local",
        AppData: @"C:\Users\TestUser\AppData\Roaming");

    public void Dispose()
    {
        if (_root.Exists)
        {
            _root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExtensionStatsAnalyzer_Normalizes_Ranks_And_Computes_Exact_Shares()
    {
        var analyzer = new ExtensionStatsAnalyzer();
        var samples = new[]
        {
            new FileExtensionSample(@"C:\a\video.MP4", 500),
            new FileExtensionSample(@"C:\a\clip.mp4", 100),
            new FileExtensionSample(@"C:\a\README", 200),
            new FileExtensionSample(@"C:\a\trailing.", 50),
            new FileExtensionSample(@"C:\a\a.zip", 100),
            new FileExtensionSample(@"C:\a\a.bin", 100),
            new FileExtensionSample(@"C:\a\tiny.log", 25),
            new FileExtensionSample(@"C:\a\note.txt", 25),
        };

        // Total = 1100 bytes; top 3 = .mp4 (600), (no ext) (250), .bin (100, beats .zip by Extension asc)
        var summary = analyzer.Analyze(samples, topN: 3, includeOtherBucket: true);

        Assert.Equal(1100, summary.TotalBytes);
        Assert.Equal(8, summary.TotalFileCount);
        Assert.Equal(6, summary.DistinctExtensionCount);
        Assert.Equal(4, summary.Items.Count);

        Assert.Equal(".mp4", summary.Items[0].Extension);
        Assert.Equal(600, summary.Items[0].Bytes);
        Assert.Equal(2, summary.Items[0].FileCount);
        Assert.Equal(600d / 1100d, summary.Items[0].Share, precision: 12);

        Assert.Equal(ExtensionStatsSummary.NoExtensionLabel, summary.Items[1].Extension);
        Assert.Equal(250, summary.Items[1].Bytes);
        Assert.Equal(2, summary.Items[1].FileCount);

        Assert.Equal(".bin", summary.Items[2].Extension);
        Assert.Equal(100, summary.Items[2].Bytes);

        Assert.Equal(ExtensionStatsSummary.OtherLabel, summary.Items[3].Extension);
        Assert.Equal(150, summary.Items[3].Bytes);
        Assert.Equal(3, summary.Items[3].FileCount);

        Assert.Equal(1.0, summary.Items.Sum(i => i.Share), precision: 12);
    }

    [Fact]
    public void ExtensionStatsAnalyzer_Handles_Empty_And_Zero_Byte_Inputs()
    {
        var analyzer = new ExtensionStatsAnalyzer();

        var empty = analyzer.Analyze(Array.Empty<FileExtensionSample>());
        Assert.Equal(0, empty.TotalBytes);
        Assert.Equal(0, empty.TotalFileCount);
        Assert.Equal(0, empty.DistinctExtensionCount);
        Assert.Empty(empty.Items);

        var zeros = analyzer.Analyze([new FileExtensionSample("empty.tmp", 0)]);
        Assert.Equal(0, zeros.TotalBytes);
        Assert.Equal(1, zeros.TotalFileCount);
        Assert.Equal(0d, Assert.Single(zeros.Items).Share);
    }

    [Fact]
    public void ExtensionStatsAnalyzer_Analyzes_SpaceSnapshot_With_Aggregate_Nodes()
    {
        var root = new SpaceNode(
            "root", @"D:\root", IsDirectory: true, Bytes: 1000, FileCount: 5, FolderCount: 1,
            [
                new SpaceNode(
                    "sub", @"D:\root\sub", IsDirectory: true, Bytes: 600, FileCount: 2, FolderCount: 0,
                    [
                        new SpaceNode("a.ISO", @"D:\root\sub\a.ISO", IsDirectory: false, Bytes: 400, FileCount: 1, FolderCount: 0, []),
                        new SpaceNode("b.iso", @"D:\root\sub\b.iso", IsDirectory: false, Bytes: 200, FileCount: 1, FolderCount: 0, []),
                    ]),
                new SpaceNode("c.png", @"D:\root\c.png", IsDirectory: false, Bytes: 250, FileCount: 1, FolderCount: 0, []),
                new SpaceNode("", @"D:\root", IsDirectory: false, Bytes: 150, FileCount: 2, FolderCount: 0, [], IsAggregateFiles: true),
            ]);

        var snap = new SpaceSnapshot(
            @"D:\root", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SpaceScanStatus.Complete, root, [], 0, 0, 0, 0, 0);

        var summary = new ExtensionStatsAnalyzer().Analyze(snap, topN: 10, includeOtherBucket: true);
        Assert.Equal(1000, summary.TotalBytes);
        Assert.Equal(5, summary.TotalFileCount);
        Assert.Equal(2, summary.DistinctExtensionCount);
        Assert.Equal([".iso", ".png", ExtensionStatsSummary.OtherLabel], summary.Items.Select(i => i.Extension).ToArray());
        Assert.Equal(150, summary.Items[2].Bytes);
        Assert.Equal(2, summary.Items[2].FileCount);
        Assert.Equal(1.0, summary.Items.Sum(i => i.Share), precision: 12);
    }

    [Fact]
    public void HammingDistance_Computes_Exact_Bit_Differences()
    {
        Assert.Equal(0, SimilarImageScanner.HammingDistance(0UL, 0UL));
        Assert.Equal(0, SimilarImageScanner.HammingDistance(0xDEADBEEF_CAFEBABEUL, 0xDEADBEEF_CAFEBABEUL));
        Assert.Equal(64, SimilarImageScanner.HammingDistance(0UL, ulong.MaxValue));
        Assert.Equal(1, SimilarImageScanner.HammingDistance(0b1010UL, 0b1011UL));
        Assert.Equal(4, SimilarImageScanner.HammingDistance(0x0UL, 0xFUL));
    }

    [Theory]
    [InlineData(ImageHashAlgorithm.DHash)]
    [InlineData(ImageHashAlgorithm.AHash)]
    public void PerceptualHash_Matches_Resized_Shaded_And_Separates_Inverted(ImageHashAlgorithm algorithm)
    {
        var baseImg = BuildHorizontalGradient(36, 32, inverted: false, brightnessOffset: 0);
        var shadedImg = BuildHorizontalGradient(18, 16, inverted: false, brightnessOffset: 8);
        var invertedImg = BuildHorizontalGradient(36, 32, inverted: true, brightnessOffset: 0);

        var hBase = SimilarImageScanner.ComputeHash(baseImg, 36, 32, algorithm);
        var hShaded = SimilarImageScanner.ComputeHash(shadedImg, 18, 16, algorithm);
        var hInverted = SimilarImageScanner.ComputeHash(invertedImg, 36, 32, algorithm);

        Assert.True(SimilarImageScanner.HammingDistance(hBase, hShaded) <= 2);
        Assert.True(SimilarImageScanner.HammingDistance(hBase, hInverted) >= 32);
    }

    [Fact]
    public void SimilarImageScanner_Groups_Similar_Bmps_And_Respects_Cap_And_Skips()
    {
        var scanDir = Path.Combine(_root.FullName, "imgs");
        Directory.CreateDirectory(scanDir);

        var aPath = Path.Combine(scanDir, "grad-a.bmp");
        var bPath = Path.Combine(scanDir, "grad-b.bmp");
        var cPath = Path.Combine(scanDir, "inv-c.bmp");

        WriteBmp24(aPath, 36, 32, BuildHorizontalGradient(36, 32, inverted: false, brightnessOffset: 0));
        WriteBmp24(bPath, 18, 16, BuildHorizontalGradient(18, 16, inverted: false, brightnessOffset: 6));
        WriteBmp24(cPath, 36, 32, BuildHorizontalGradient(36, 32, inverted: true, brightnessOffset: 0));

        var scanner = new SimilarImageScanner();
        var result = scanner.Scan(
            scanDir,
            new SimilarImageScanOptions(ImageHashAlgorithm.DHash, MaxHammingDistance: 6),
            TestContext.Current.CancellationToken);

        Assert.Equal(SpaceScanStatus.Complete, result.Status);
        Assert.Equal(3, result.ImagesHashed);
        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Images.Count);
        Assert.Contains(group.Images, i => i.Name == "grad-a.bmp");
        Assert.Contains(group.Images, i => i.Name == "grad-b.bmp");
        Assert.DoesNotContain(group.Images, i => i.Name == "inv-c.bmp");

        // Verify MaxFiles cap stops early with Partial status.
        var capped = scanner.Scan(
            scanDir,
            new SimilarImageScanOptions(ImageHashAlgorithm.DHash, MaxHammingDistance: 6, MaxFiles: 1),
            TestContext.Current.CancellationToken);
        Assert.True(capped.HitMaxFilesCap);
        Assert.Equal(SpaceScanStatus.Partial, capped.Status);
        Assert.Equal(1, capped.ImagesHashed);

        // Verify reparse points and cloud-only files are skipped without opening.
        var stubReader = new StubFileReader(
            list: _ =>
            [
                new DirectoryEntry("link.bmp", EntryKind.ReparsePoint, DateTime.UtcNow),
                new DirectoryEntry("cloud.bmp", EntryKind.CloudOnly, DateTime.UtcNow),
            ]);
        var skipResult = new SimilarImageScanner(stubReader, new NeverOpenContentReader(), TimeProvider.System)
            .Scan(scanDir, cancel: TestContext.Current.CancellationToken);
        Assert.Equal(1, skipResult.SkippedLinks);
        Assert.Equal(1, skipResult.SkippedCloudOnly);
        Assert.Equal(0, skipResult.ImagesHashed);

        // Verify CancellationToken cancels cleanly.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = scanner.Scan(scanDir, cancel: cts.Token);
        Assert.Equal(SpaceScanStatus.Cancelled, cancelled.Status);
    }

    [Fact]
    public void SimilarImageSelectionPolicy_Defaults_To_Zero_And_Refuses_Deleting_Last_Copy()
    {
        var now = DateTimeOffset.UtcNow;
        var group = new SimilarImageGroup(
            "sim-dhash-0000000000000001",
            ImageHashAlgorithm.DHash,
            6,
            [
                new ImageHashEntry(@"D:\pics\big.bmp", "big.bmp", @"D:\pics", 5000, now, 1, ImageHashAlgorithm.DHash, 1000, 1000),
                new ImageHashEntry(@"D:\pics\small.bmp", "small.bmp", @"D:\pics", 2000, now.AddMinutes(1), 1, ImageHashAlgorithm.DHash, 500, 500),
            ]);

        var result = new SimilarImageScanResult(
            @"D:\pics", ImageHashAlgorithm.DHash, 6, now, now, SpaceScanStatus.Complete,
            [group], 1, 2, 0, 0, 0, 0, 0, HitMaxFilesCap: false);

        // Default 0 checked.
        Assert.Empty(SimilarImageSelectionPolicy.CreateDefaultSelection());
        Assert.Empty(SimilarImageSelectionPolicy.GetDefaultCheckedPaths(result));
        Assert.False(SimilarImageSelectionPolicy.ValidateSelection(result, new HashSet<string>(), out _));

        // Selecting one copy is allowed; selecting the last remaining copy is forbidden.
        var oneSelected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"D:\pics\small.bmp" };
        Assert.True(SimilarImageSelectionPolicy.ValidateSelection(result, oneSelected, out var invalid1));
        Assert.Empty(invalid1);
        Assert.False(SimilarImageSelectionPolicy.CanToggleSelection(group, oneSelected, @"D:\pics\big.bmp", isSelecting: true));
        Assert.True(SimilarImageSelectionPolicy.CanToggleSelection(group, oneSelected, @"D:\pics\small.bmp", isSelecting: false));

        var bothSelected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"D:\pics\big.bmp", @"D:\pics\small.bmp" };
        Assert.False(SimilarImageSelectionPolicy.ValidateSelection(result, bothSelected, out var invalid2));
        Assert.Equal([group.GroupId], invalid2);

        // Unknown paths fail closed.
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"D:\pics\other.bmp" };
        Assert.False(SimilarImageSelectionPolicy.ValidateSelection(result, unknown, out _));

        // SelectKeepBest leaves highest-resolution copy unchecked.
        var bestSelection = SimilarImageSelectionPolicy.SelectKeepBest([group]);
        Assert.Equal([@"D:\pics\small.bmp"], bestSelection.ToArray());
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData(@"C:\Program Files\MyApp\Cache")]
    [InlineData(@"C:\Program Files (x86)\MyApp\Cache")]
    [InlineData(@"C:\ProgramData\MyApp\Cache")]
    [InlineData(@"C:\Users\TestUser")]
    [InlineData(@"C:\Users\TestUser\AppData\Local")]
    [InlineData(@"C:\Users\TestUser\AppData\Roaming")]
    [InlineData(@"C:\Users\TestUser\Documents")]
    [InlineData(@"C:\Users\TestUser\Documents\Project\cache")]
    [InlineData(@"C:\Users\TestUser\Desktop\Cache")]
    [InlineData(@"C:\Users\TestUser\Pictures\Thumbnails")]
    [InlineData(@"C:\Users\TestUser\Music\Cache")]
    [InlineData(@"C:\Users\TestUser\Videos\Cache")]
    [InlineData(@"C:\Users\TestUser\Downloads\Temp")]
    [InlineData(@"C:\Users\TestUser\OneDrive\App\Cache")]
    [InlineData(@"C:\Users\TestUser\OneDrive - Work\App\Cache")]
    [InlineData(@"D:\Repo\.git")]
    [InlineData(@"D:\Repo\.git\logs")]
    [InlineData(@"C:\Users\TestUser\.ssh\cache")]
    [InlineData(@"C:\Users\TestUser\.gnupg\logs")]
    [InlineData(@"C:\Users\TestUser\.aws\cache")]
    [InlineData(@"C:\Users\TestUser\.azure\logs")]
    [InlineData(@"C:\Users\TestUser\.kube\cache")]
    [InlineData(@"C:\Users\TestUser\AppData\Local\Google\Chrome\User Data\Default\Cache")]
    [InlineData(@"C:\Users\TestUser\AppData\Local\Microsoft\Edge\User Data\Default\Cookies")]
    [InlineData(@"C:\Users\TestUser\AppData\Roaming\Mozilla\Firefox\Profiles\abc.default\cache2")]
    [InlineData(@"C:\Users\TestUser\AppData\Local\MyApp\Login Data")]
    [InlineData(@"C:\Users\TestUser\AppData\Local\MyApp\Cookies")]
    [InlineData(@"C:\Users\TestUser\AppData\Local\MyApp\Local Storage\cache")]
    [InlineData(@"\\server\share\cache")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"\\?\C:\Users\TestUser\AppData\Local\MyApp\Cache")]
    [InlineData(@"C:\App\NUL\cache")]
    [InlineData(@"relative\cache")]
    [InlineData(@".\cache")]
    [InlineData(@"C:App\cache")]
    [InlineData(@"\App\cache")]
    [InlineData(@"C:\Users\TestUser\AppData\Local\MyApp\Cache\..\..\..\Documents")]
    [InlineData(@"C:\Users\TestUser\AppData\Local\MyApp\Cache:stream")]
    [InlineData(@"C:\Users\TestUser\AppData\Local\MyApp\data")]
    [InlineData(@"C:\Users\TestUser\AppData\Local\Cache")]
    [InlineData(@"D:\Cache")]
    public void CustomCacheRulePolicy_Rejects_Unsafe_Or_Broad_Folders(string path)
    {
        var result = CustomCacheRulePolicy.ValidateFolder(path, SyntheticEnv, isReparsePoint: _ => false);
        Assert.False(result.IsValid, $"Expected rejection for '{path}' but got accepted as '{result.NormalizedPath}'.");
        Assert.False(string.IsNullOrWhiteSpace(result.RejectCode));
    }

    [Fact]
    public void CustomCacheRulePolicy_Rejects_Reparse_Points()
    {
        var result = CustomCacheRulePolicy.ValidateFolder(
            @"C:\Users\TestUser\AppData\Local\MyApp\Cache",
            SyntheticEnv,
            isReparsePoint: p => string.Equals(p, @"C:\Users\TestUser\AppData\Local\MyApp", StringComparison.OrdinalIgnoreCase));

        Assert.False(result.IsValid);
        Assert.Equal("reparse_point", result.RejectCode);
    }

    [Theory]
    [InlineData(@"C:\Users\TestUser\AppData\Local\MyApp\Cache")]
    [InlineData(@"C:\Users\TestUser\AppData\Local\MyApp\Cache\Images")]
    [InlineData(@"C:\Users\TestUser\AppData\Roaming\MyTool\Code Cache")]
    [InlineData(@"C:\Users\TestUser\AppData\Local\MyTool\logs")]
    [InlineData(@"C:\Users\TestUser\.mytool\cache")]
    [InlineData(@"D:\Dev\Project\build-cache")]
    [InlineData(@"D:\Tools\App\tmp")]
    public void CustomCacheRulePolicy_Accepts_Explicit_Safe_Cache_Subpaths(string path)
    {
        var result = CustomCacheRulePolicy.ValidateFolder(path, SyntheticEnv, isReparsePoint: _ => false);
        Assert.True(result.IsValid, $"Expected acceptance for '{path}' but got '{result.RejectCode}': {result.Message}");
        Assert.Equal(path, result.NormalizedPath);
    }

    [Fact]
    public void CustomCacheRuleStore_RoundTrips_And_Fails_Closed_On_Corrupt_File()
    {
        var storePath = Path.Combine(_root.FullName, "custom-cache-rules.json");
        var store = new CustomCacheRuleStore(storePath, SyntheticEnv, isReparsePoint: _ => false);

        // Missing file.
        var missing = store.Load();
        Assert.Equal(CustomCacheRuleStoreStatus.Missing, missing.Status);
        Assert.Empty(missing.Entries);

        // Valid save + reload.
        var entry = new CustomCacheRuleEntry(
            Id: "custom.myapp.cache",
            DisplayName: "MyApp Cache",
            FolderPath: @"C:\Users\TestUser\AppData\Local\MyApp\Cache",
            Enabled: true,
            MinAgeDays: 7,
            CreatedAt: DateTimeOffset.UtcNow);
        Assert.True(store.TrySave([entry], out var saveError), saveError);
        var loaded = store.Load();
        Assert.Equal(CustomCacheRuleStoreStatus.Ok, loaded.Status);
        Assert.Single(loaded.Entries);
        Assert.Equal(entry.FolderPath, loaded.Entries[0].FolderPath);

        // Unsafe entry rejected without modifying store.
        var unsafeEntry = entry with { Id = "custom.bad", FolderPath = @"C:\Users\TestUser\Documents" };
        Assert.False(store.TrySave([entry, unsafeEntry], out _));
        Assert.Single(store.Load().Entries);

        // Duplicate IDs rejected.
        Assert.False(store.TrySave([entry, entry], out _));

        // Corrupt file returns Corrupt status and refuses overwrite on save (fail-closed).
        const string corruptContent = "{ not valid json !!!";
        File.WriteAllText(storePath, corruptContent);

        var corrupt = store.Load();
        Assert.Equal(CustomCacheRuleStoreStatus.Corrupt, corrupt.Status);
        Assert.Empty(corrupt.Entries);
        Assert.False(store.TrySave([entry], out _));
        Assert.Equal(corruptContent, File.ReadAllText(storePath));
    }

    private static byte[] BuildHorizontalGradient(int width, int height, bool inverted, int brightnessOffset)
    {
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var raw = (int)Math.Round(255.0 * x / Math.Max(1, width - 1));
                if (inverted)
                {
                    raw = 255 - raw;
                }

                pixels[y * width + x] = (byte)Math.Clamp(raw + brightnessOffset, 0, 255);
            }
        }

        return pixels;
    }

    private static void WriteBmp24(string path, int width, int height, byte[] grayscale)
    {
        var stride = ((width * 3 + 3) / 4) * 4;
        var pixelBytes = stride * height;
        var fileSize = 54 + pixelBytes;
        var data = new byte[fileSize];

        data[0] = (byte)'B';
        data[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(2, 4), (uint)fileSize);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10, 4), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(14, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22, 4), height);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28, 2), 24);

        for (var y = 0; y < height; y++)
        {
            var dstRow = height - 1 - y;
            var rowOffset = 54 + dstRow * stride;
            for (var x = 0; x < width; x++)
            {
                var v = grayscale[y * width + x];
                var p = rowOffset + x * 3;
                data[p] = v;
                data[p + 1] = v;
                data[p + 2] = v;
            }
        }

        File.WriteAllBytes(path, data);
    }

    private sealed class StubFileReader(
        Func<string, IReadOnlyList<DirectoryEntry>> list) : IFileReader
    {
        public RootState Probe(string directory) => RootState.Directory;
        public IReadOnlyList<DirectoryEntry> List(string directory) => list(directory);
        public FileFacts Identify(string file) => throw new FileNotFoundException(file);
    }

    private sealed class NeverOpenContentReader : IFileContentReader
    {
        public Stream? TryOpenVerifiedRead(string fullPath, FileFacts expectedFacts, out DuplicateSkipReason skipReason)
        {
            throw new InvalidOperationException($"Should not open {fullPath}");
        }
    }
}
