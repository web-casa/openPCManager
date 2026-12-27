using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Space;

/// <summary>
/// Strictly read-only disk space analyzer built on <see cref="IFileReader"/>.
/// Never follows reparse points, never opens cloud-only placeholders, and deduplicates hard links.
/// </summary>
public sealed class SpaceScanner(IFileReader reader, TimeProvider clock)
{
    public const int MaxDepth = 64;
    public const int MaxDirectFilesPerFolder = 12;
    public const int TopFolderLimit = 20;

    private const int ProgressFolderInterval = 50;
    private const int ProgressFileInterval = 250;

    public SpaceSnapshot Scan(string rootPath, CancellationToken cancel = default, IProgress<SpaceScanProgress>? progress = null)
    {
        var startedAt = clock.GetUtcNow();
        if (string.IsNullOrWhiteSpace(rootPath) || !Path.IsPathFullyQualified(rootPath))
        {
            var empty = EmptyRoot(rootPath ?? "");
            return new(rootPath ?? "", startedAt, clock.GetUtcNow(), SpaceScanStatus.Failed, empty, [], 0, 0, 0, 0, 0);
        }

        var normalizedRoot = NormalizeRoot(rootPath);
        var rootState = reader.Probe(normalizedRoot);
        if (rootState != RootState.Directory)
        {
            var empty = EmptyRoot(normalizedRoot);
            return rootState switch
            {
                RootState.ReparsePoint => new(normalizedRoot, startedAt, clock.GetUtcNow(), SpaceScanStatus.Partial, empty, [], 1, 0, 0, 0, 0),
                RootState.AccessDenied or RootState.Unreadable => new(normalizedRoot, startedAt, clock.GetUtcNow(), SpaceScanStatus.Partial, empty, [], 0, 0, 1, 0, 0),
                _ => new(normalizedRoot, startedAt, clock.GetUtcNow(), SpaceScanStatus.Failed, empty, [], 0, 0, 0, 0, 0),
            };
        }

        var rootBuilder = new FolderBuilder(DisplayName(normalizedRoot), normalizedRoot);
        var stack = new Stack<(FolderBuilder Node, int Depth)>();
        var visitOrder = new List<FolderBuilder> { rootBuilder };
        var seenIdentities = new HashSet<FileIdentity>();

        var filesScanned = 0;
        var foldersScanned = 0;
        var totalBytes = 0L;
        var skippedLinks = 0;
        var skippedCloudOnly = 0;
        var skippedInaccessible = 0;
        var hardLinkDuplicates = 0;
        var hardLinkSavedBytes = 0L;
        var lastReportedFiles = 0;
        var lastReportedFolders = 0;

        stack.Push((rootBuilder, 0));

        while (stack.TryPop(out var current))
        {
            if (cancel.IsCancellationRequested)
            {
                break;
            }

            var (dir, depth) = current;
            foldersScanned++;

            if (foldersScanned - lastReportedFolders >= ProgressFolderInterval || filesScanned - lastReportedFiles >= ProgressFileInterval)
            {
                lastReportedFolders = foldersScanned;
                lastReportedFiles = filesScanned;
                progress?.Report(new(dir.FullPath, filesScanned, foldersScanned, totalBytes));
            }

            IReadOnlyList<DirectoryEntry> entries;
            try
            {
                entries = reader.List(dir.FullPath);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or FileNotFoundException or DirectoryNotFoundException)
            {
                skippedInaccessible++;
                continue;
            }

            var sorted = entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var childDirs = new List<FolderBuilder>();

            foreach (var entry in sorted)
            {
                if (cancel.IsCancellationRequested)
                {
                    break;
                }

                var childPath = Path.Join(dir.FullPath, entry.Name);
                switch (entry.Kind)
                {
                    case EntryKind.ReparsePoint:
                        skippedLinks++;
                        break;

                    case EntryKind.CloudOnly:
                        skippedCloudOnly++;
                        break;

                    case EntryKind.Directory:
                        if (depth >= MaxDepth)
                        {
                            skippedInaccessible++;
                        }
                        else
                        {
                            var child = new FolderBuilder(entry.Name, childPath);
                            dir.ChildDirs.Add(child);
                            childDirs.Add(child);
                            visitOrder.Add(child);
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
                        if (seenIdentities.Add(facts.Identity))
                        {
                            totalBytes += facts.Bytes;
                            dir.DirectBytes += facts.Bytes;
                            dir.DirectFileCount++;
                            dir.AddFile(entry.Name, childPath, facts.Bytes);
                        }
                        else
                        {
                            hardLinkDuplicates++;
                            hardLinkSavedBytes += facts.Bytes;
                        }

                        if (filesScanned - lastReportedFiles >= ProgressFileInterval)
                        {
                            lastReportedFiles = filesScanned;
                            lastReportedFolders = foldersScanned;
                            progress?.Report(new(dir.FullPath, filesScanned, foldersScanned, totalBytes));
                        }

                        break;
                }
            }

            // Push in reverse alphabetical order so stack pops alphabetically.
            for (var i = childDirs.Count - 1; i >= 0; i--)
            {
                stack.Push((childDirs[i], depth + 1));
            }
        }

        progress?.Report(new(normalizedRoot, filesScanned, foldersScanned, totalBytes));

        var builtMap = new Dictionary<FolderBuilder, SpaceNode>(visitOrder.Count);
        for (var i = visitOrder.Count - 1; i >= 0; i--)
        {
            var builder = visitOrder[i];
            var children = new List<SpaceNode>();
            var folderCount = 0;
            var fileCount = builder.DirectFileCount;
            var bytes = builder.DirectBytes;

            foreach (var childDir in builder.ChildDirs)
            {
                if (!builtMap.TryGetValue(childDir, out var childNode))
                {
                    continue;
                }

                bytes += childNode.Bytes;
                fileCount += childNode.FileCount;
                folderCount += 1 + childNode.FolderCount;
                if (childNode.Bytes > 0 || childNode.FileCount > 0)
                {
                    children.Add(childNode);
                }
            }

            if (builder.TopFiles.Count > 0)
            {
                foreach (var file in builder.TopFiles)
                {
                    children.Add(new(file.Name, file.FullPath, IsDirectory: false, file.Bytes, FileCount: 1, FolderCount: 0, Children: []));
                }

                if (builder.OverflowFileCount > 0 && builder.OverflowFileBytes > 0)
                {
                    children.Add(new(
                        "",
                        builder.FullPath,
                        IsDirectory: false,
                        builder.OverflowFileBytes,
                        builder.OverflowFileCount,
                        FolderCount: 0,
                        Children: [],
                        IsAggregateFiles: true));
                }

                builder.TopFiles.Clear();
            }

            children.Sort(static (a, b) =>
            {
                var byBytes = b.Bytes.CompareTo(a.Bytes);
                if (byBytes != 0)
                {
                    return byBytes;
                }

                var byKind = b.IsDirectory.CompareTo(a.IsDirectory);
                return byKind != 0 ? byKind : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            });

            builder.Built = new(builder.Name, builder.FullPath, IsDirectory: true, bytes, fileCount, folderCount, children);
            builtMap[builder] = builder.Built;
        }

        var rootNode = rootBuilder.Built!;
        var topFolders = BuildTopFolders(rootBuilder);
        var status = cancel.IsCancellationRequested
            ? SpaceScanStatus.Cancelled
            : skippedInaccessible > 0
                ? SpaceScanStatus.Partial
                : SpaceScanStatus.Complete;

        return new(
            normalizedRoot,
            startedAt,
            clock.GetUtcNow(),
            status,
            rootNode,
            topFolders,
            skippedLinks,
            skippedCloudOnly,
            skippedInaccessible,
            hardLinkDuplicates,
            hardLinkSavedBytes);
    }

    /// <summary>Returns the breadcrumb chain from <paramref name="root"/> to <paramref name="targetFullPath"/>, or null if absent.</summary>
    public static IReadOnlyList<SpaceNode>? FindPath(SpaceNode root, string targetFullPath)
    {
        if (string.IsNullOrWhiteSpace(targetFullPath))
        {
            return null;
        }

        var stack = new Stack<(SpaceNode Node, int Depth)>();
        var path = new List<SpaceNode>();
        stack.Push((root, 0));

        while (stack.TryPop(out var current))
        {
            if (current.Depth < path.Count)
            {
                path.RemoveRange(current.Depth, path.Count - current.Depth);
            }

            path.Add(current.Node);
            if (current.Node.IsDirectory
                && string.Equals(current.Node.FullPath, targetFullPath, StringComparison.OrdinalIgnoreCase))
            {
                return path.ToList();
            }

            for (var i = current.Node.Children.Count - 1; i >= 0; i--)
            {
                var child = current.Node.Children[i];
                if (child.IsDirectory)
                {
                    stack.Push((child, current.Depth + 1));
                }
            }
        }

        return null;
    }

    private static List<SpaceFolderRank> BuildTopFolders(FolderBuilder rootBuilder)
    {
        var rootBytes = rootBuilder.Built!.Bytes;
        if (rootBytes <= 0)
        {
            return [];
        }

        var eligible = new List<SpaceNode>();
        var stack = new Stack<(FolderBuilder Builder, int Depth)>();
        stack.Push((rootBuilder, 0));

        while (stack.TryPop(out var current))
        {
            var (builder, depth) = current;
            var node = builder.Built;
            if (node is null)
            {
                continue;
            }

            if (depth > 0 && node.Bytes > 0)
            {
                var childDirCount = builder.ChildDirs.Count;
                var maxChildDirBytes = 0L;
                foreach (var c in builder.ChildDirs)
                {
                    if (c.Built is not null && c.Built.Bytes > maxChildDirBytes)
                    {
                        maxChildDirBytes = c.Built.Bytes;
                    }
                }

                var isUseful = depth == 1
                    || builder.DirectBytes > 0
                    || childDirCount == 0
                    || (childDirCount >= 2 && maxChildDirBytes < node.Bytes * 0.98);
                if (isUseful)
                {
                    eligible.Add(node);
                }
            }

            for (var i = builder.ChildDirs.Count - 1; i >= 0; i--)
            {
                stack.Push((builder.ChildDirs[i], depth + 1));
            }
        }

        return eligible
            .OrderByDescending(n => n.Bytes)
            .ThenBy(n => n.FullPath, StringComparer.OrdinalIgnoreCase)
            .Take(TopFolderLimit)
            .Select(n => new SpaceFolderRank(n.Name, n.FullPath, n.Bytes, (double)n.Bytes / rootBytes, n.FileCount, n))
            .ToList();
    }

    private static SpaceNode EmptyRoot(string path) =>
        new(DisplayName(path), path, IsDirectory: true, Bytes: 0, FileCount: 0, FolderCount: 0, Children: []);

    private static string NormalizeRoot(string rootPath)
    {
        var full = Path.GetFullPath(rootPath);
        var pathRoot = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(pathRoot) && string.Equals(full, pathRoot, StringComparison.OrdinalIgnoreCase))
        {
            return full;
        }

        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string DisplayName(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path;
        }

        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private sealed class FolderBuilder(string name, string fullPath)
    {
        public string Name { get; } = name;
        public string FullPath { get; } = fullPath;
        public long DirectBytes { get; set; }
        public int DirectFileCount { get; set; }
        public List<(string Name, string FullPath, long Bytes)> TopFiles { get; } = new(MaxDirectFilesPerFolder + 1);
        public long OverflowFileBytes { get; private set; }
        public int OverflowFileCount { get; private set; }
        public List<FolderBuilder> ChildDirs { get; } = [];
        public SpaceNode? Built { get; set; }

        public void AddFile(string name, string fullPath, long bytes)
        {
            var entry = (name, fullPath, bytes);
            if (TopFiles.Count == MaxDirectFilesPerFolder)
            {
                var last = TopFiles[^1];
                if (CompareEntries(entry, last) >= 0)
                {
                    OverflowFileBytes += bytes;
                    OverflowFileCount++;
                    return;
                }
            }

            var insertAt = 0;
            while (insertAt < TopFiles.Count && CompareEntries(TopFiles[insertAt], entry) < 0)
            {
                insertAt++;
            }

            TopFiles.Insert(insertAt, entry);
            if (TopFiles.Count > MaxDirectFilesPerFolder)
            {
                var evicted = TopFiles[^1];
                TopFiles.RemoveAt(TopFiles.Count - 1);
                OverflowFileBytes += evicted.Bytes;
                OverflowFileCount++;
            }
        }

        private static int CompareEntries((string Name, string FullPath, long Bytes) a, (string Name, string FullPath, long Bytes) b)
        {
            var byBytes = b.Bytes.CompareTo(a.Bytes);
            return byBytes != 0 ? byBytes : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        }
    }
}
