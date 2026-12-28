namespace OpenPCManager.Core.Space;

/// <summary>
/// Pure WinDirStat-style per-extension aggregator. Normalizes extensions to lowercase
/// (or <see cref="ExtensionStatsSummary.NoExtensionLabel"/>), ranks deterministically by
/// <see cref="ExtensionStatItem.Bytes"/> descending then <see cref="ExtensionStatItem.Extension"/> ascending,
/// and optionally folds the tail into <see cref="ExtensionStatsSummary.OtherLabel"/>.
/// </summary>
public sealed class ExtensionStatsAnalyzer : IExtensionStatsAnalyzer
{
    public const int DefaultTopN = 12;

    public ExtensionStatsSummary Analyze(
        IEnumerable<FileExtensionSample> files,
        int topN = DefaultTopN,
        bool includeOtherBucket = true)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentOutOfRangeException.ThrowIfNegative(topN);

        var buckets = new Dictionary<string, (long Bytes, int Count)>(StringComparer.Ordinal);
        long totalBytes = 0;
        var totalFileCount = 0;

        foreach (var file in files)
        {
            var ext = NormalizeExtension(file.FileNameOrPath);
            var safeBytes = Math.Max(0L, file.Bytes);
            AddSample(buckets, ext, safeBytes, 1);
            totalBytes += safeBytes;
            totalFileCount++;
        }

        return BuildSummary(buckets, totalBytes, totalFileCount, rolledUpBytes: 0, rolledUpCount: 0, topN, includeOtherBucket);
    }

    public ExtensionStatsSummary Analyze(
        SpaceNode root,
        int topN = DefaultTopN,
        bool includeOtherBucket = true)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentOutOfRangeException.ThrowIfNegative(topN);

        var buckets = new Dictionary<string, (long Bytes, int Count)>(StringComparer.Ordinal);
        long totalBytes = 0;
        var totalFileCount = 0;
        long rolledUpBytes = 0;
        var rolledUpCount = 0;

        var stack = new Stack<SpaceNode>();
        stack.Push(root);

        while (stack.TryPop(out var node))
        {
            if (node.IsDirectory)
            {
                for (var i = node.Children.Count - 1; i >= 0; i--)
                {
                    stack.Push(node.Children[i]);
                }

                continue;
            }

            var safeBytes = Math.Max(0L, node.Bytes);
            var safeCount = Math.Max(0, node.FileCount);

            if (node.IsAggregateFiles)
            {
                rolledUpBytes += safeBytes;
                rolledUpCount += safeCount;
                totalBytes += safeBytes;
                totalFileCount += safeCount;
                continue;
            }

            var nameOrPath = !string.IsNullOrWhiteSpace(node.Name) ? node.Name : node.FullPath;
            var ext = NormalizeExtension(nameOrPath);
            var count = safeCount > 0 ? safeCount : 1;
            AddSample(buckets, ext, safeBytes, count);
            totalBytes += safeBytes;
            totalFileCount += count;
        }

        return BuildSummary(buckets, totalBytes, totalFileCount, rolledUpBytes, rolledUpCount, topN, includeOtherBucket);
    }

    public ExtensionStatsSummary Analyze(
        SpaceSnapshot snapshot,
        int topN = DefaultTopN,
        bool includeOtherBucket = true)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Analyze(snapshot.Root, topN, includeOtherBucket);
    }

    /// <summary>
    /// Extracts and lowercases the file extension (e.g. <c>".png"</c>), returning
    /// <see cref="ExtensionStatsSummary.NoExtensionLabel"/> when none is present.
    /// </summary>
    public static string NormalizeExtension(string? fileNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrPath))
        {
            return ExtensionStatsSummary.NoExtensionLabel;
        }

        var trimmed = fileNameOrPath.Trim();
        var lastSep = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
        var fileName = lastSep >= 0 ? trimmed[(lastSep + 1)..] : trimmed;
        if (fileName.Length == 0)
        {
            return ExtensionStatsSummary.NoExtensionLabel;
        }

        var lastDot = fileName.LastIndexOf('.');
        if (lastDot < 0 || lastDot == fileName.Length - 1)
        {
            return ExtensionStatsSummary.NoExtensionLabel;
        }

        return fileName[lastDot..].ToLowerInvariant();
    }

    private static void AddSample(
        Dictionary<string, (long Bytes, int Count)> buckets,
        string extension,
        long bytes,
        int count)
    {
        if (buckets.TryGetValue(extension, out var existing))
        {
            buckets[extension] = (existing.Bytes + bytes, existing.Count + count);
        }
        else
        {
            buckets[extension] = (bytes, count);
        }
    }

    private static ExtensionStatsSummary BuildSummary(
        Dictionary<string, (long Bytes, int Count)> buckets,
        long totalBytes,
        int totalFileCount,
        long rolledUpBytes,
        int rolledUpCount,
        int topN,
        bool includeOtherBucket)
    {
        var sorted = buckets
            .OrderByDescending(kvp => kvp.Value.Bytes)
            .ThenBy(kvp => kvp.Key, StringComparer.Ordinal)
            .ToList();

        var distinctCount = sorted.Count;
        var takeCount = Math.Min(topN, sorted.Count);
        var items = new List<ExtensionStatItem>(takeCount + (includeOtherBucket ? 1 : 0));

        for (var i = 0; i < takeCount; i++)
        {
            var (ext, stats) = sorted[i];
            items.Add(new ExtensionStatItem(ext, stats.Bytes, stats.Count, ComputeShare(stats.Bytes, totalBytes)));
        }

        if (includeOtherBucket)
        {
            long otherBytes = rolledUpBytes;
            var otherCount = rolledUpCount;
            for (var i = takeCount; i < sorted.Count; i++)
            {
                otherBytes += sorted[i].Value.Bytes;
                otherCount += sorted[i].Value.Count;
            }

            if (otherCount > 0 || otherBytes > 0)
            {
                items.Add(new ExtensionStatItem(
                    ExtensionStatsSummary.OtherLabel,
                    otherBytes,
                    otherCount,
                    ComputeShare(otherBytes, totalBytes)));
            }
        }

        return new ExtensionStatsSummary(totalBytes, totalFileCount, distinctCount, items);
    }

    private static double ComputeShare(long bytes, long totalBytes) =>
        totalBytes > 0 ? Math.Clamp((double)bytes / totalBytes, 0d, 1d) : 0d;
}
