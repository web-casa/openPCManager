namespace OpenPCManager.Core.Space;

public sealed record SpaceNode(
    string Name,
    string FullPath,
    bool IsDirectory,
    long Bytes,
    int FileCount,
    int FolderCount,
    IReadOnlyList<SpaceNode> Children,
    bool IsAggregateFiles = false);

public sealed record SpaceFolderRank(
    string Name,
    string FullPath,
    long Bytes,
    double Share,
    int FileCount,
    SpaceNode Node);

public sealed record SpaceScanProgress(
    string CurrentPath,
    int FilesScanned,
    int FoldersScanned,
    long TotalBytes);

public enum SpaceScanStatus { Complete, Partial, Cancelled, Failed }

public sealed record SpaceSnapshot(
    string RootPath,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    SpaceScanStatus Status,
    SpaceNode Root,
    IReadOnlyList<SpaceFolderRank> TopFolders,
    int SkippedLinks,
    int SkippedCloudOnly,
    int SkippedInaccessible,
    int HardLinkDuplicates,
    long HardLinkSavedBytes);

public sealed record TreemapInput(
    string Label,
    string FullPath,
    long Bytes,
    bool IsDirectory,
    bool IsAggregate,
    SpaceNode? Node);

public sealed record TreemapRect(
    double X,
    double Y,
    double Width,
    double Height,
    long Bytes,
    double Share,
    int ColorIndex,
    string Label,
    string FullPath,
    bool IsDirectory,
    bool IsAggregate,
    SpaceNode? Node);
