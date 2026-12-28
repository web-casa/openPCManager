using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Space;

/// <summary>
/// Strictly read-only large-file scanner built on <see cref="IFileReader"/>.
/// Never follows reparse points, never opens cloud-only placeholders, skips protected directories,
/// deduplicates hard links, and keeps a bounded sorted Top-N list.
/// </summary>
public sealed class LargeFileScanner(
    IFileReader reader,
    TimeProvider clock,
    IReadOnlyList<string>? protectedPrefixes = null)
{
    public const int MaxDepth = 64;
    private const int ProgressFolderInterval = 50;
    private const int ProgressFileInterval = 250;

    private readonly IReadOnlyList<string> _protectedPrefixes = protectedPrefixes ?? [];

    public LargeFileSnapshot Scan(
        string rootPath,
        LargeFileScanOptions? options = null,
        CancellationToken cancel = default,
        IProgress<LargeFileScanProgress>? progress = null)
    {
        var opts = options ?? new LargeFileScanOptions();
        var minBytes = Math.Max(1L, opts.MinBytes);
        var maxResults = Math.Max(1, opts.MaxResults);
        var startedAt = clock.GetUtcNow();

        if (!UserFileSafetyPolicy.TryNormalizeLocalPath(rootPath, out var normalizedRoot))
        {
            return new(rootPath ?? "", minBytes, startedAt, clock.GetUtcNow(), SpaceScanStatus.Failed, [], 0, 0, 0, 0, 0, 0, 0);
        }

        if (UserFileSafetyPolicy.IsProtectedDirectory(normalizedRoot, _protectedPrefixes))
        {
            return new(normalizedRoot, minBytes, startedAt, clock.GetUtcNow(), SpaceScanStatus.Partial, [], 0, 0, 0, 0, 0, SkippedProtectedDirs: 1, HardLinkDuplicates: 0);
        }

        var rootState = reader.Probe(normalizedRoot);
        if (rootState != RootState.Directory)
        {
            return rootState switch
            {
                RootState.ReparsePoint => new(normalizedRoot, minBytes, startedAt, clock.GetUtcNow(), SpaceScanStatus.Partial, [], 0, 0, 1, 0, 0, 0, 0),
                RootState.AccessDenied or RootState.Unreadable => new(normalizedRoot, minBytes, startedAt, clock.GetUtcNow(), SpaceScanStatus.Partial, [], 0, 0, 0, 0, 1, 0, 0),
                _ => new(normalizedRoot, minBytes, startedAt, clock.GetUtcNow(), SpaceScanStatus.Failed, [], 0, 0, 0, 0, 0, 0, 0),
            };
        }

        var stack = new Stack<(string Path, int Depth)>();
        var seenIdentities = new HashSet<FileIdentity>();
        var top = new List<LargeFileItem>((int)Math.Min((long)maxResults + 1, 512));

        var filesScanned = 0;
        var foldersScanned = 0;
        var totalMatchedCount = 0;
        var totalMatchedBytes = 0L;
        var skippedLinks = 0;
        var skippedCloudOnly = 0;
        var skippedInaccessible = 0;
        var skippedProtectedDirs = 0;
        var hardLinkDuplicates = 0;
        var lastReportedFiles = 0;
        var lastReportedFolders = 0;

        stack.Push((normalizedRoot, 0));

        while (stack.TryPop(out var current))
        {
            if (cancel.IsCancellationRequested)
            {
                break;
            }

            var (dirPath, depth) = current;
            foldersScanned++;

            if (foldersScanned - lastReportedFolders >= ProgressFolderInterval || filesScanned - lastReportedFiles >= ProgressFileInterval)
            {
                lastReportedFolders = foldersScanned;
                lastReportedFiles = filesScanned;
                progress?.Report(new(dirPath, filesScanned, foldersScanned, totalMatchedCount, totalMatchedBytes));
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
                            totalMatchedCount++;
                            totalMatchedBytes += facts.Bytes;
                            AddBounded(top, maxResults, new LargeFileItem(
                                UserFileSafetyPolicy.MakeFileId(childPath),
                                entry.Name,
                                childPath,
                                dirPath,
                                facts.Bytes,
                                facts.ModifiedUtc,
                                facts.Identity,
                                facts.Links,
                                UserFileSafetyPolicy.ClassifyCategory(entry.Name)));
                        }

                        if (filesScanned - lastReportedFiles >= ProgressFileInterval)
                        {
                            lastReportedFiles = filesScanned;
                            lastReportedFolders = foldersScanned;
                            progress?.Report(new(dirPath, filesScanned, foldersScanned, totalMatchedCount, totalMatchedBytes));
                        }

                        break;
                }
            }

            for (var i = childDirs.Count - 1; i >= 0; i--)
            {
                stack.Push((childDirs[i], depth + 1));
            }
        }

        progress?.Report(new(normalizedRoot, filesScanned, foldersScanned, totalMatchedCount, totalMatchedBytes));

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
            top,
            totalMatchedCount,
            totalMatchedBytes,
            skippedLinks,
            skippedCloudOnly,
            skippedInaccessible,
            skippedProtectedDirs,
            hardLinkDuplicates);
    }

    private static void AddBounded(List<LargeFileItem> top, int maxResults, LargeFileItem candidate)
    {
        if (top.Count == maxResults && CompareItems(candidate, top[^1]) >= 0)
        {
            return;
        }

        var idx = top.BinarySearch(candidate, Comparer<LargeFileItem>.Create(CompareItems));
        if (idx < 0)
        {
            idx = ~idx;
        }

        top.Insert(idx, candidate);
        if (top.Count > maxResults)
        {
            top.RemoveAt(top.Count - 1);
        }
    }

    private static int CompareItems(LargeFileItem a, LargeFileItem b)
    {
        var byBytes = b.Bytes.CompareTo(a.Bytes);
        return byBytes != 0 ? byBytes : StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath);
    }
}
