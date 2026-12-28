namespace OpenPCManager.Core.Space;

/// <summary>Lightweight file sample used for extension aggregation without building a full <see cref="SpaceNode"/> tree.</summary>
public readonly record struct FileExtensionSample(string FileNameOrPath, long Bytes);

/// <summary>Per-extension disk usage statistics, sorted deterministically by bytes descending then extension ascending.</summary>
public sealed record ExtensionStatItem(
    string Extension,
    long Bytes,
    int FileCount,
    double Share);

/// <summary>Aggregated extension statistics summary for a folder tree or file sample set.</summary>
public sealed record ExtensionStatsSummary(
    long TotalBytes,
    int TotalFileCount,
    int DistinctExtensionCount,
    IReadOnlyList<ExtensionStatItem> Items)
{
    public const string NoExtensionLabel = "(no ext)";
    public const string OtherLabel = "(other)";
}

/// <summary>Pure WinDirStat-style per-extension disk space aggregator.</summary>
public interface IExtensionStatsAnalyzer
{
    ExtensionStatsSummary Analyze(
        IEnumerable<FileExtensionSample> files,
        int topN = ExtensionStatsAnalyzer.DefaultTopN,
        bool includeOtherBucket = true);

    ExtensionStatsSummary Analyze(
        SpaceNode root,
        int topN = ExtensionStatsAnalyzer.DefaultTopN,
        bool includeOtherBucket = true);

    ExtensionStatsSummary Analyze(
        SpaceSnapshot snapshot,
        int topN = ExtensionStatsAnalyzer.DefaultTopN,
        bool includeOtherBucket = true);
}
