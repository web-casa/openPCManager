using System.Buffers.Binary;
using System.Numerics;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;

namespace OpenPCManager.Windows;

/// <summary>Decoded 8-bit grayscale image buffer used for pure-managed perceptual hashing.</summary>
public readonly record struct DecodedImage(int Width, int Height, byte[] GrayscalePixels);

/// <summary>
/// Strictly read-only, pure-managed perceptual image similarity scanner supporting <c>dHash</c>
/// (9x8 horizontal gradient) and <c>aHash</c> (8x8 mean threshold) with zero extra NuGet packages.
/// Includes a safe built-in uncompressed BMP decoder and accepts an optional stream decoder delegate
/// (e.g. a WPF <c>BitmapDecoder</c> adapter supplied by the UI layer).
/// </summary>
public sealed class SimilarImageScanner(
    IFileReader reader,
    IFileContentReader contentReader,
    TimeProvider clock,
    Func<Stream, DecodedImage?>? streamDecoder = null,
    IReadOnlyList<string>? protectedPrefixes = null) : ISimilarImageScanner
{
    public const int MaxDepth = 64;
    public const int MaxDecodedDimension = 16_384;
    public const long MaxDecodedPixels = 16L * 1024 * 1024;
    public const long MaxFileBytesToDecode = 64L * 1024 * 1024;

    private const int ProgressInterval = 64;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bmp", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif",
    };

    private readonly IReadOnlyList<string> _protectedPrefixes = protectedPrefixes ?? [];

    public SimilarImageScanner()
        : this(new FileReader(), new FileReader(), TimeProvider.System)
    {
    }

    public static int HammingDistance(ulong a, ulong b) =>
        BitOperations.PopCount(a ^ b);

    public static ulong ComputeDHash(ReadOnlySpan<byte> grayscalePixels, int width, int height)
    {
        var grid = DownsampleGrayscale(grayscalePixels, width, height, dstWidth: 9, dstHeight: 8);
        ulong hash = 0;
        var bit = 0;
        for (var y = 0; y < 8; y++)
        {
            var row = y * 9;
            for (var x = 0; x < 8; x++)
            {
                if (grid[row + x] > grid[row + x + 1])
                {
                    hash |= 1UL << bit;
                }

                bit++;
            }
        }

        return hash;
    }

    public static ulong ComputeAHash(ReadOnlySpan<byte> grayscalePixels, int width, int height)
    {
        var grid = DownsampleGrayscale(grayscalePixels, width, height, dstWidth: 8, dstHeight: 8);
        long sum = 0;
        for (var i = 0; i < grid.Length; i++)
        {
            sum += grid[i];
        }

        var mean = sum / 64.0;
        ulong hash = 0;
        for (var i = 0; i < 64; i++)
        {
            if (grid[i] >= mean)
            {
                hash |= 1UL << i;
            }
        }

        return hash;
    }

    public static ulong ComputeHash(
        ReadOnlySpan<byte> grayscalePixels,
        int width,
        int height,
        ImageHashAlgorithm algorithm) =>
        algorithm switch
        {
            ImageHashAlgorithm.DHash => ComputeDHash(grayscalePixels, width, height),
            ImageHashAlgorithm.AHash => ComputeAHash(grayscalePixels, width, height),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unsupported image hash algorithm."),
        };

    public ulong? ComputeHash(
        string filePath,
        ImageHashAlgorithm algorithm = ImageHashAlgorithm.DHash,
        CancellationToken cancel = default)
    {
        if (cancel.IsCancellationRequested || !UserFileSafetyPolicy.TryNormalizeLocalPath(filePath, out var normalized))
        {
            return null;
        }

        FileFacts facts;
        try
        {
            facts = reader.Identify(normalized);
        }
        catch (Exception e) when (e is LinkedPathException or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
        {
            return null;
        }

        if (facts.Bytes <= 0 || facts.Bytes > MaxFileBytesToDecode)
        {
            return null;
        }

        return TryHashFile(normalized, facts, algorithm, cancel, out var hash, out _, out _, out _)
            ? hash
            : null;
    }

    public SimilarImageScanResult Scan(
        string rootPath,
        SimilarImageScanOptions? options = null,
        CancellationToken cancel = default,
        IProgress<SimilarImageScanProgress>? progress = null)
    {
        var opts = options ?? new SimilarImageScanOptions();
        var maxDistance = Math.Clamp(opts.MaxHammingDistance, 0, 64);
        var maxFiles = Math.Max(1, opts.MaxFiles);
        var maxGroups = Math.Max(1, opts.MaxGroups);
        var minBytes = Math.Max(1L, opts.MinBytes);
        var startedAt = clock.GetUtcNow();

        if (!UserFileSafetyPolicy.TryNormalizeLocalPath(rootPath, out var normalizedRoot))
        {
            return Empty(rootPath ?? "", opts.Algorithm, maxDistance, startedAt, SpaceScanStatus.Failed);
        }

        if (UserFileSafetyPolicy.IsProtectedDirectory(normalizedRoot, _protectedPrefixes))
        {
            return new SimilarImageScanResult(
                normalizedRoot, opts.Algorithm, maxDistance, startedAt, clock.GetUtcNow(), SpaceScanStatus.Partial,
                [], 0, 0, 0, 0, 0, 0, SkippedProtectedDirs: 1, HitMaxFilesCap: false);
        }

        var rootState = reader.Probe(normalizedRoot);
        if (rootState != RootState.Directory)
        {
            return rootState switch
            {
                RootState.ReparsePoint => new SimilarImageScanResult(
                    normalizedRoot, opts.Algorithm, maxDistance, startedAt, clock.GetUtcNow(), SpaceScanStatus.Partial,
                    [], 0, 0, SkippedLinks: 1, 0, 0, 0, 0, HitMaxFilesCap: false),
                RootState.AccessDenied or RootState.Unreadable => new SimilarImageScanResult(
                    normalizedRoot, opts.Algorithm, maxDistance, startedAt, clock.GetUtcNow(), SpaceScanStatus.Partial,
                    [], 0, 0, 0, 0, SkippedInaccessible: 1, 0, 0, HitMaxFilesCap: false),
                _ => Empty(normalizedRoot, opts.Algorithm, maxDistance, startedAt, SpaceScanStatus.Failed),
            };
        }

        var stack = new Stack<(string Path, int Depth)>();
        var seenIdentities = new HashSet<FileIdentity>();
        var entries = new List<ImageHashEntry>();

        var filesScanned = 0;
        var skippedLinks = 0;
        var skippedCloudOnly = 0;
        var skippedInaccessible = 0;
        var skippedUnsupported = 0;
        var skippedProtectedDirs = 0;
        var hitCap = false;

        stack.Push((normalizedRoot, 0));

        while (stack.TryPop(out var current))
        {
            if (cancel.IsCancellationRequested || hitCap)
            {
                break;
            }

            var (dirPath, depth) = current;
            IReadOnlyList<DirectoryEntry> dirEntries;
            try
            {
                dirEntries = reader.List(dirPath);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or FileNotFoundException or DirectoryNotFoundException)
            {
                skippedInaccessible++;
                continue;
            }

            var sorted = dirEntries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var childDirs = new List<string>();

            foreach (var entry in sorted)
            {
                if (cancel.IsCancellationRequested)
                {
                    break;
                }

                var childPath = Path.Join(dirPath, entry.Name);
                switch (entry.Kind)
                {
                    case EntryKind.ReparsePoint:
                        skippedLinks++;
                        break;

                    case EntryKind.CloudOnly:
                        skippedCloudOnly++;
                        break;

                    case EntryKind.Directory:
                        if (UserFileSafetyPolicy.IsProtectedDirectory(childPath, _protectedPrefixes))
                        {
                            skippedProtectedDirs++;
                        }
                        else if (depth >= MaxDepth)
                        {
                            skippedInaccessible++;
                        }
                        else
                        {
                            childDirs.Add(childPath);
                        }

                        break;

                    case EntryKind.File:
                        var ext = Path.GetExtension(entry.Name);
                        if (!ImageExtensions.Contains(ext))
                        {
                            break;
                        }

                        if (filesScanned >= maxFiles)
                        {
                            hitCap = true;
                            break;
                        }

                        filesScanned++;
                        FileFacts facts;
                        try
                        {
                            facts = reader.Identify(childPath);
                        }
                        catch (LinkedPathException)
                        {
                            skippedLinks++;
                            break;
                        }
                        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
                        {
                            skippedInaccessible++;
                            break;
                        }

                        if (!seenIdentities.Add(facts.Identity))
                        {
                            break;
                        }

                        if (facts.Bytes < minBytes || facts.Bytes > MaxFileBytesToDecode)
                        {
                            skippedUnsupported++;
                            break;
                        }

                        if (TryHashFile(childPath, facts, opts.Algorithm, cancel, out var hash, out var width, out var height, out var skip))
                        {
                            entries.Add(new ImageHashEntry(
                                childPath,
                                entry.Name,
                                dirPath,
                                facts.Bytes,
                                facts.ModifiedUtc,
                                hash,
                                opts.Algorithm,
                                width,
                                height,
                                facts.Identity));
                        }
                        else if (!cancel.IsCancellationRequested)
                        {
                            switch (skip)
                            {
                                case DuplicateSkipReason.Link:
                                    skippedLinks++;
                                    break;
                                case DuplicateSkipReason.CloudOnly:
                                    skippedCloudOnly++;
                                    break;
                                case DuplicateSkipReason.Inaccessible:
                                case DuplicateSkipReason.Changed:
                                    skippedInaccessible++;
                                    break;
                                default:
                                    skippedUnsupported++;
                                    break;
                            }
                        }

                        if (filesScanned == 1 || filesScanned % ProgressInterval == 0)
                        {
                            progress?.Report(new SimilarImageScanProgress(childPath, filesScanned, entries.Count, 0));
                        }

                        break;
                }

                if (hitCap)
                {
                    break;
                }
            }

            if (!hitCap)
            {
                for (var i = childDirs.Count - 1; i >= 0; i--)
                {
                    stack.Push((childDirs[i], depth + 1));
                }
            }
        }

        var groups = cancel.IsCancellationRequested
            ? []
            : GroupSimilarImages(entries, opts.Algorithm, maxDistance);

        var totalGroupCount = groups.Count;
        var shownGroups = groups.Count > maxGroups ? groups.Take(maxGroups).ToList() : groups;

        progress?.Report(new SimilarImageScanProgress(normalizedRoot, filesScanned, entries.Count, totalGroupCount));

        var status = cancel.IsCancellationRequested
            ? SpaceScanStatus.Cancelled
            : skippedInaccessible > 0 || hitCap
                ? SpaceScanStatus.Partial
                : SpaceScanStatus.Complete;

        return new SimilarImageScanResult(
            normalizedRoot,
            opts.Algorithm,
            maxDistance,
            startedAt,
            clock.GetUtcNow(),
            status,
            shownGroups,
            totalGroupCount,
            entries.Count,
            skippedLinks,
            skippedCloudOnly,
            skippedInaccessible,
            skippedUnsupported,
            skippedProtectedDirs,
            hitCap);
    }

    /// <summary>
    /// Groups hashed images deterministically using anchor-based clustering so every member of a group
    /// stays within <paramref name="maxDistance"/> Hamming bits of the group's anchor hash.
    /// </summary>
    public static List<SimilarImageGroup> GroupSimilarImages(
        IReadOnlyList<ImageHashEntry> entries,
        ImageHashAlgorithm algorithm,
        int maxDistance)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var threshold = Math.Clamp(maxDistance, 0, 64);
        if (entries.Count < 2)
        {
            return [];
        }

        var ordered = entries
            .OrderBy(e => e.ModifiedUtc)
            .ThenBy(e => e.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var assigned = new bool[ordered.Count];
        var groups = new List<SimilarImageGroup>();

        for (var i = 0; i < ordered.Count; i++)
        {
            if (assigned[i])
            {
                continue;
            }

            var anchor = ordered[i];
            List<ImageHashEntry>? members = null;

            for (var j = i + 1; j < ordered.Count; j++)
            {
                if (assigned[j])
                {
                    continue;
                }

                if (HammingDistance(anchor.Hash, ordered[j].Hash) <= threshold)
                {
                    if (members is null)
                    {
                        members = [anchor];
                        assigned[i] = true;
                    }

                    members.Add(ordered[j]);
                    assigned[j] = true;
                }
            }

            if (members is not null && members.Count >= 2)
            {
                var sortedMembers = members
                    .OrderByDescending(m => (long)Math.Max(0, m.Width) * Math.Max(0, m.Height))
                    .ThenByDescending(m => m.Bytes)
                    .ThenBy(m => m.ModifiedUtc)
                    .ThenBy(m => m.FullPath, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                groups.Add(new SimilarImageGroup(
                    SimilarImageGroup.MakeGroupId(algorithm, anchor.Hash),
                    algorithm,
                    threshold,
                    sortedMembers));
            }
        }

        groups.Sort(static (a, b) =>
        {
            var byReclaim = b.ReclaimableBytes.CompareTo(a.ReclaimableBytes);
            if (byReclaim != 0)
            {
                return byReclaim;
            }

            var byCount = b.Images.Count.CompareTo(a.Images.Count);
            return byCount != 0 ? byCount : StringComparer.Ordinal.Compare(a.GroupId, b.GroupId);
        });

        return groups;
    }

    /// <summary>
    /// Decodes an uncompressed <c>BI_RGB</c> BMP stream (8-bit paletted, 24-bit BGR, or 32-bit BGRA)
    /// into an 8-bit grayscale buffer with strict dimension and pixel-count bounds.
    /// </summary>
    public static bool TryDecodeBmp(Stream stream, out DecodedImage image)
    {
        image = default;
        if (stream is null || !stream.CanRead)
        {
            return false;
        }

        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        long totalRead = 0;
        while (true)
        {
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > MaxFileBytesToDecode)
            {
                return false;
            }

            ms.Write(buffer, 0, read);
        }

        var data = ms.GetBuffer().AsSpan(0, (int)ms.Length);
        if (data.Length < 54 || data[0] != (byte)'B' || data[1] != (byte)'M')
        {
            return false;
        }

        var pixelOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(10, 4));
        var dibSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(14, 4));
        if (dibSize < 40 || 14L + dibSize > data.Length)
        {
            return false;
        }

        var width = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(18, 4));
        var rawHeight = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(22, 4));
        var planes = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(26, 2));
        var bpp = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(28, 2));
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(30, 4));
        var colorsUsed = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(46, 4));

        if (width <= 0 || rawHeight == 0 || rawHeight == int.MinValue || planes != 1 || compression != 0)
        {
            return false;
        }

        var topDown = rawHeight < 0;
        var height = Math.Abs(rawHeight);
        if (width > MaxDecodedDimension || height > MaxDecodedDimension || (long)width * height > MaxDecodedPixels)
        {
            return false;
        }

        if (bpp is not (8 or 24 or 32))
        {
            return false;
        }

        var rowStride = (((long)width * bpp + 31) / 32) * 4;
        var requiredPixelBytes = rowStride * height;
        if (pixelOffset >= data.Length || pixelOffset + requiredPixelBytes > data.Length)
        {
            return false;
        }

        byte[]? paletteGray = null;
        if (bpp == 8)
        {
            var paletteOffset = 14L + dibSize;
            var paletteCount = colorsUsed == 0 ? 256 : Math.Min((int)colorsUsed, 256);
            if (paletteOffset + paletteCount * 4L > pixelOffset)
            {
                return false;
            }

            paletteGray = new byte[256];
            for (var i = 0; i < paletteCount; i++)
            {
                var p = (int)paletteOffset + i * 4;
                paletteGray[i] = RgbToGray(data[p + 2], data[p + 1], data[p]);
            }
        }

        var gray = new byte[width * height];
        var pixels = data[(int)pixelOffset..];

        for (var y = 0; y < height; y++)
        {
            var srcRow = topDown ? y : height - 1 - y;
            var srcOffset = (int)(srcRow * rowStride);
            var dstOffset = y * width;

            if (bpp == 8)
            {
                for (var x = 0; x < width; x++)
                {
                    gray[dstOffset + x] = paletteGray![pixels[srcOffset + x]];
                }
            }
            else if (bpp == 24)
            {
                for (var x = 0; x < width; x++)
                {
                    var p = srcOffset + x * 3;
                    gray[dstOffset + x] = RgbToGray(pixels[p + 2], pixels[p + 1], pixels[p]);
                }
            }
            else
            {
                for (var x = 0; x < width; x++)
                {
                    var p = srcOffset + x * 4;
                    gray[dstOffset + x] = RgbToGray(pixels[p + 2], pixels[p + 1], pixels[p]);
                }
            }
        }

        image = new DecodedImage(width, height, gray);
        return true;
    }

    private bool TryHashFile(
        string fullPath,
        FileFacts facts,
        ImageHashAlgorithm algorithm,
        CancellationToken cancel,
        out ulong hash,
        out int width,
        out int height,
        out DuplicateSkipReason skipReason)
    {
        hash = 0;
        width = 0;
        height = 0;
        skipReason = DuplicateSkipReason.None;

        if (cancel.IsCancellationRequested)
        {
            return false;
        }

        Stream? stream = null;
        try
        {
            stream = contentReader.TryOpenVerifiedRead(fullPath, facts, out skipReason);
            if (stream is null)
            {
                return false;
            }

            DecodedImage decoded;
            if (streamDecoder is not null)
            {
                var custom = streamDecoder(stream);
                if (custom is not { Width: > 0, Height: > 0, GrayscalePixels: not null } img
                    || (long)img.Width * img.Height > img.GrayscalePixels.Length)
                {
                    return false;
                }

                decoded = img;
            }
            else if (!TryDecodeBmp(stream, out decoded))
            {
                return false;
            }

            width = decoded.Width;
            height = decoded.Height;
            hash = ComputeHash(decoded.GrayscalePixels.AsSpan(0, decoded.Width * decoded.Height), decoded.Width, decoded.Height, algorithm);
            return true;
        }
        catch (LinkedPathException)
        {
            skipReason = DuplicateSkipReason.Link;
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            skipReason = DuplicateSkipReason.Changed;
            return false;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            skipReason = DuplicateSkipReason.Inaccessible;
            return false;
        }
        finally
        {
            stream?.Dispose();
        }
    }

    private static byte[] DownsampleGrayscale(
        ReadOnlySpan<byte> pixels,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(srcWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(srcHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dstWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dstHeight);

        if ((long)srcWidth * srcHeight > pixels.Length)
        {
            throw new ArgumentException("Pixel buffer is smaller than width * height.", nameof(pixels));
        }

        var output = new byte[dstWidth * dstHeight];
        for (var dy = 0; dy < dstHeight; dy++)
        {
            var y0 = (double)dy * srcHeight / dstHeight;
            var y1 = (double)(dy + 1) * srcHeight / dstHeight;
            var syStart = Math.Clamp((int)Math.Floor(y0), 0, srcHeight - 1);
            var syEnd = Math.Clamp((int)Math.Ceiling(y1), syStart + 1, srcHeight);

            for (var dx = 0; dx < dstWidth; dx++)
            {
                var x0 = (double)dx * srcWidth / dstWidth;
                var x1 = (double)(dx + 1) * srcWidth / dstWidth;
                var sxStart = Math.Clamp((int)Math.Floor(x0), 0, srcWidth - 1);
                var sxEnd = Math.Clamp((int)Math.Ceiling(x1), sxStart + 1, srcWidth);

                long sum = 0;
                var count = 0;
                for (var sy = syStart; sy < syEnd; sy++)
                {
                    var rowOffset = sy * srcWidth;
                    for (var sx = sxStart; sx < sxEnd; sx++)
                    {
                        sum += pixels[rowOffset + sx];
                        count++;
                    }
                }

                output[dy * dstWidth + dx] = count > 0 ? (byte)(sum / count) : (byte)0;
            }
        }

        return output;
    }

    private static byte RgbToGray(byte r, byte g, byte b) =>
        (byte)((77 * r + 150 * g + 29 * b) >> 8);

    private static SimilarImageScanResult Empty(
        string root,
        ImageHashAlgorithm algorithm,
        int maxDistance,
        DateTimeOffset startedAt,
        SpaceScanStatus status) =>
        new(root, algorithm, maxDistance, startedAt, DateTimeOffset.UtcNow, status, [], 0, 0, 0, 0, 0, 0, 0, HitMaxFilesCap: false);
}
