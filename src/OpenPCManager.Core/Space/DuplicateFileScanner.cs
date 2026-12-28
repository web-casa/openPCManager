using System.IO.Hashing;
using System.Security.Cryptography;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Space;

/// <summary>
/// Strictly read-only 3-stage duplicate file scanner inspired by Czkawka / fclones:
/// Stage 1: walk + hard-link deduplication by <see cref="FileIdentity"/> + size bucketing.
/// Stage 2: partial head/tail fingerprint using <see cref="XxHash3"/>.
/// Stage 3: streaming full-file <see cref="SHA256"/> confirmation.
/// </summary>
public sealed class DuplicateFileScanner(
    IFileReader reader,
    IFileContentReader contentReader,
    TimeProvider clock,
    IReadOnlyList<string>? protectedPrefixes = null)
{
    public const int MaxDepth = 64;
    public const int PartialChunkBytes = 16 * 1024;
    public const int FullReadBufferBytes = 128 * 1024;

    private const int ProgressFolderInterval = 50;
    private const int ProgressFileInterval = 250;
    private const int ProgressHashInterval = 64;

    private readonly IReadOnlyList<string> _protectedPrefixes = protectedPrefixes ?? [];

    private sealed record ScannedCandidate(string Name, string FullPath, string ParentDirectory, FileFacts Facts);

    public DuplicateFileSnapshot Scan(
        string rootPath,
        DuplicateFileScanOptions? options = null,
        CancellationToken cancel = default,
        IProgress<DuplicateFileScanProgress>? progress = null)
    {
        var opts = options ?? new DuplicateFileScanOptions();
        var minBytes = Math.Max(1L, opts.MinBytes);
        var maxGroups = Math.Max(1, opts.MaxGroups);
        var startedAt = clock.GetUtcNow();

        if (!UserFileSafetyPolicy.TryNormalizeLocalPath(rootPath, out var normalizedRoot))
        {
            return Empty(rootPath ?? "", minBytes, startedAt, SpaceScanStatus.Failed);
        }

        if (UserFileSafetyPolicy.IsProtectedDirectory(normalizedRoot, _protectedPrefixes))
        {
            return new(normalizedRoot, minBytes, startedAt, clock.GetUtcNow(), SpaceScanStatus.Partial,
                [], 0, 0, 0, 0, 0, 0, SkippedProtectedDirs: 1, SkippedChanged: 0, HardLinkDuplicates: 0);
        }

        var rootState = reader.Probe(normalizedRoot);
        if (rootState != RootState.Directory)
        {
            return rootState switch
            {
                RootState.ReparsePoint => new(normalizedRoot, minBytes, startedAt, clock.GetUtcNow(), SpaceScanStatus.Partial,
                    [], 0, 0, 0, SkippedLinks: 1, 0, 0, 0, 0, 0),
                RootState.AccessDenied or RootState.Unreadable => new(normalizedRoot, minBytes, startedAt, clock.GetUtcNow(), SpaceScanStatus.Partial,
                    [], 0, 0, 0, 0, 0, SkippedInaccessible: 1, 0, 0, 0),
                _ => Empty(normalizedRoot, minBytes, startedAt, SpaceScanStatus.Failed),
            };
        }

        // Stage 1: Walk, deduplicate hard links, and bucket by exact file size.
        var stack = new Stack<(string Path, int Depth)>();
        var seenIdentities = new HashSet<FileIdentity>();
        var bySize = new Dictionary<long, List<ScannedCandidate>>();

        var foldersScanned = 0;
        var filesScanned = 0;
        var skippedLinks = 0;
        var skippedCloudOnly = 0;
        var skippedInaccessible = 0;
        var skippedProtectedDirs = 0;
        var skippedChanged = 0;
        var hardLinkDuplicates = 0;
        var lastReportedFolders = 0;
        var lastReportedFiles = 0;

        stack.Push((normalizedRoot, 0));

        while (stack.TryPop(out var current))
        {
            if (cancel.IsCancellationRequested)
            {
                break;
            }

            var (dirPath, depth) = current;
            foldersScanned++;

            if (foldersScanned - lastReportedFolders >= ProgressFolderInterval
                || filesScanned - lastReportedFiles >= ProgressFileInterval)
            {
                lastReportedFolders = foldersScanned;
                lastReportedFiles = filesScanned;
                progress?.Report(new(DuplicateScanStage.Walking, dirPath, foldersScanned, filesScanned, 0, 0, 0, 0));
            }

            IReadOnlyList<DirectoryEntry> entries;
            try
            {
                entries = reader.List(dirPath);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or FileNotFoundException or DirectoryNotFoundException)
            {
                skippedInaccessible++;
                continue;
            }

            var sorted = entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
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

                        filesScanned++;
                        if (!seenIdentities.Add(facts.Identity))
                        {
                            hardLinkDuplicates++;
                            break;
                        }

                        if (facts.Bytes >= minBytes)
                        {
                            if (!bySize.TryGetValue(facts.Bytes, out var bucket))
                            {
                                bucket = [];
                                bySize[facts.Bytes] = bucket;
                            }

                            bucket.Add(new ScannedCandidate(entry.Name, childPath, dirPath, facts));
                        }

                        if (filesScanned - lastReportedFiles >= ProgressFileInterval)
                        {
                            lastReportedFiles = filesScanned;
                            lastReportedFolders = foldersScanned;
                            progress?.Report(new(DuplicateScanStage.Walking, dirPath, foldersScanned, filesScanned, 0, 0, 0, 0));
                        }

                        break;
                }
            }

            for (var i = childDirs.Count - 1; i >= 0; i--)
            {
                stack.Push((childDirs[i], depth + 1));
            }
        }

        // Keep only size buckets with >= 2 distinct physical files, ordered by max possible wasted bytes.
        var sizeBuckets = bySize
            .Where(kvp => kvp.Value.Count >= 2)
            .OrderByDescending(kvp => (long)(kvp.Value.Count - 1) * kvp.Key)
            .Select(kvp => (Size: kvp.Key, Candidates: kvp.Value))
            .ToList();

        // Stage 2: Partial head/tail XxHash3 fingerprint.
        var partialTotal = sizeBuckets.Sum(b => b.Candidates.Count);
        var partialProcessed = 0;
        var partialBuckets = new List<(long Size, List<ScannedCandidate> Candidates)>();

        if (!cancel.IsCancellationRequested && partialTotal > 0)
        {
            var head = new byte[PartialChunkBytes];
            var tail = new byte[PartialChunkBytes];
            var xx = new XxHash3();

            progress?.Report(new(DuplicateScanStage.PartialHashing, normalizedRoot, foldersScanned, filesScanned, 0, partialTotal, 0, 0));

            foreach (var (size, candidates) in sizeBuckets)
            {
                if (cancel.IsCancellationRequested)
                {
                    break;
                }

                var byPartial = new Dictionary<ulong, List<ScannedCandidate>>();
                foreach (var candidate in candidates)
                {
                    if (cancel.IsCancellationRequested)
                    {
                        break;
                    }

                    partialProcessed++;
                    if (partialProcessed == 1 || partialProcessed == partialTotal || partialProcessed % ProgressHashInterval == 0)
                    {
                        progress?.Report(new(DuplicateScanStage.PartialHashing, candidate.FullPath, foldersScanned, filesScanned, partialProcessed, partialTotal, 0, 0));
                    }

                    if (!TryComputePartialHash(candidate, xx, head, tail, out var partialHash, out var skip))
                    {
                        RecordSkip(skip, ref skippedLinks, ref skippedCloudOnly, ref skippedInaccessible, ref skippedChanged);
                        continue;
                    }

                    if (!byPartial.TryGetValue(partialHash, out var list))
                    {
                        list = [];
                        byPartial[partialHash] = list;
                    }

                    list.Add(candidate);
                }

                foreach (var group in byPartial.Values)
                {
                    if (group.Count >= 2)
                    {
                        partialBuckets.Add((size, group));
                    }
                }
            }
        }

        // Stage 3: Full streaming SHA-256 confirmation.
        var fullTotal = partialBuckets.Sum(b => b.Candidates.Count);
        var fullProcessed = 0;
        var confirmedGroups = new List<DuplicateGroup>();
        var runningWasted = 0L;

        if (!cancel.IsCancellationRequested && fullTotal > 0)
        {
            var buffer = new byte[FullReadBufferBytes];
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            progress?.Report(new(DuplicateScanStage.FullHashing, normalizedRoot, foldersScanned, filesScanned, 0, fullTotal, 0, 0));

            foreach (var (size, candidates) in partialBuckets)
            {
                if (cancel.IsCancellationRequested)
                {
                    break;
                }

                var bySha256 = new Dictionary<string, List<ScannedCandidate>>(StringComparer.Ordinal);
                foreach (var candidate in candidates)
                {
                    if (cancel.IsCancellationRequested)
                    {
                        break;
                    }

                    fullProcessed++;
                    if (fullProcessed == 1 || fullProcessed == fullTotal || fullProcessed % ProgressHashInterval == 0)
                    {
                        progress?.Report(new(DuplicateScanStage.FullHashing, candidate.FullPath, foldersScanned, filesScanned, fullProcessed, fullTotal, confirmedGroups.Count, runningWasted));
                    }

                    if (!TryComputeSha256(candidate, hasher, buffer, cancel, out var sha256Hex, out var skip))
                    {
                        if (!cancel.IsCancellationRequested)
                        {
                            RecordSkip(skip, ref skippedLinks, ref skippedCloudOnly, ref skippedInaccessible, ref skippedChanged);
                        }

                        continue;
                    }

                    if (!bySha256.TryGetValue(sha256Hex, out var list))
                    {
                        list = [];
                        bySha256[sha256Hex] = list;
                    }

                    list.Add(candidate);
                }

                if (cancel.IsCancellationRequested)
                {
                    break;
                }

                foreach (var (sha256Hex, list) in bySha256)
                {
                    if (list.Count < 2)
                    {
                        continue;
                    }

                    var members = list
                        .OrderBy(c => c.Facts.ModifiedUtc)
                        .ThenBy(c => c.FullPath, StringComparer.OrdinalIgnoreCase)
                        .Select(c => new DuplicateFileItem(
                            UserFileSafetyPolicy.MakeFileId(c.FullPath),
                            c.Name,
                            c.FullPath,
                            c.ParentDirectory,
                            c.Facts.Bytes,
                            c.Facts.ModifiedUtc,
                            c.Facts.Identity,
                            c.Facts.Links,
                            UserFileSafetyPolicy.ClassifyCategory(c.Name)))
                        .ToList();

                    var group = new DuplicateGroup(
                        DuplicateGroup.MakeGroupId(sha256Hex),
                        sha256Hex,
                        size,
                        members[0].Category,
                        members);
                    confirmedGroups.Add(group);
                    runningWasted += group.WastedBytes;
                }
            }
        }

        confirmedGroups.Sort((a, b) =>
        {
            var byWasted = b.WastedBytes.CompareTo(a.WastedBytes);
            if (byWasted != 0) return byWasted;
            var bySize = b.FileBytes.CompareTo(a.FileBytes);
            return bySize != 0 ? bySize : StringComparer.Ordinal.Compare(a.Sha256Hex, b.Sha256Hex);
        });

        var totalGroupCount = confirmedGroups.Count;
        var totalDuplicateFileCount = confirmedGroups.Sum(g => g.Files.Count);
        var totalWastedBytes = confirmedGroups.Sum(g => g.WastedBytes);
        var shownGroups = confirmedGroups.Count > maxGroups
            ? confirmedGroups.Take(maxGroups).ToList()
            : confirmedGroups;

        progress?.Report(new(DuplicateScanStage.FullHashing, normalizedRoot, foldersScanned, filesScanned, fullProcessed, fullTotal, totalGroupCount, totalWastedBytes));

        var status = cancel.IsCancellationRequested
            ? SpaceScanStatus.Cancelled
            : skippedInaccessible > 0
                ? SpaceScanStatus.Partial
                : SpaceScanStatus.Complete;

        return new(
            normalizedRoot,
            minBytes,
            startedAt,
            clock.GetUtcNow(),
            status,
            shownGroups,
            totalGroupCount,
            totalDuplicateFileCount,
            totalWastedBytes,
            skippedLinks,
            skippedCloudOnly,
            skippedInaccessible,
            skippedProtectedDirs,
            skippedChanged,
            hardLinkDuplicates);
    }

    private bool TryComputePartialHash(
        ScannedCandidate candidate,
        XxHash3 xx,
        byte[] head,
        byte[] tail,
        out ulong hash,
        out DuplicateSkipReason skipReason)
    {
        hash = 0;
        skipReason = DuplicateSkipReason.None;
        Stream? stream = null;
        try
        {
            stream = contentReader.TryOpenVerifiedRead(candidate.FullPath, candidate.Facts, out skipReason);
            if (stream is null)
            {
                return false;
            }

            xx.Reset();
            var bytes = candidate.Facts.Bytes;
            if (bytes <= PartialChunkBytes * 2L)
            {
                var firstLen = (int)Math.Min(bytes, PartialChunkBytes);
                if (!ReadExact(stream, head.AsSpan(0, firstLen)))
                {
                    skipReason = DuplicateSkipReason.Changed;
                    return false;
                }

                xx.Append(head.AsSpan(0, firstLen));

                var remaining = (int)(bytes - firstLen);
                if (remaining > 0)
                {
                    if (!ReadExact(stream, tail.AsSpan(0, remaining)))
                    {
                        skipReason = DuplicateSkipReason.Changed;
                        return false;
                    }

                    xx.Append(tail.AsSpan(0, remaining));
                }
            }
            else
            {
                if (!ReadExact(stream, head.AsSpan(0, PartialChunkBytes)))
                {
                    skipReason = DuplicateSkipReason.Changed;
                    return false;
                }

                xx.Append(head.AsSpan(0, PartialChunkBytes));

                if (stream.CanSeek)
                {
                    stream.Seek(bytes - PartialChunkBytes, SeekOrigin.Begin);
                    if (!ReadExact(stream, tail.AsSpan(0, PartialChunkBytes)))
                    {
                        skipReason = DuplicateSkipReason.Changed;
                        return false;
                    }

                    xx.Append(tail.AsSpan(0, PartialChunkBytes));
                }
            }

            hash = xx.GetCurrentHashAsUInt64();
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

    private bool TryComputeSha256(
        ScannedCandidate candidate,
        IncrementalHash hasher,
        byte[] buffer,
        CancellationToken cancel,
        out string sha256Hex,
        out DuplicateSkipReason skipReason)
    {
        sha256Hex = "";
        skipReason = DuplicateSkipReason.None;
        Stream? stream = null;
        try
        {
            stream = contentReader.TryOpenVerifiedRead(candidate.FullPath, candidate.Facts, out skipReason);
            if (stream is null)
            {
                return false;
            }

            // Reset any residual state from an earlier aborted file.
            _ = hasher.GetHashAndReset();

            var totalRead = 0L;
            while (true)
            {
                if (cancel.IsCancellationRequested)
                {
                    return false;
                }

                var read = stream.Read(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
                if (totalRead > candidate.Facts.Bytes)
                {
                    skipReason = DuplicateSkipReason.Changed;
                    return false;
                }

                hasher.AppendData(buffer, 0, read);
            }

            if (totalRead != candidate.Facts.Bytes)
            {
                skipReason = DuplicateSkipReason.Changed;
                return false;
            }

            sha256Hex = Convert.ToHexStringLower(hasher.GetHashAndReset());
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

    private static bool ReadExact(Stream stream, Span<byte> destination)
    {
        var offset = 0;
        while (offset < destination.Length)
        {
            var read = stream.Read(destination[offset..]);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    private static void RecordSkip(
        DuplicateSkipReason reason,
        ref int skippedLinks,
        ref int skippedCloudOnly,
        ref int skippedInaccessible,
        ref int skippedChanged)
    {
        switch (reason)
        {
            case DuplicateSkipReason.Link:
                skippedLinks++;
                break;
            case DuplicateSkipReason.CloudOnly:
                skippedCloudOnly++;
                break;
            case DuplicateSkipReason.Changed:
                skippedChanged++;
                break;
            default:
                skippedInaccessible++;
                break;
        }
    }

    private DuplicateFileSnapshot Empty(string root, long minBytes, DateTimeOffset startedAt, SpaceScanStatus status) =>
        new(root, minBytes, startedAt, clock.GetUtcNow(), status, [], 0, 0, 0, 0, 0, 0, 0, 0, 0);
}
