using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Space;

public enum DuplicateScanStage { Walking, PartialHashing, FullHashing }

public enum DuplicateSkipReason { None, Link, CloudOnly, Inaccessible, Changed }

/// <summary>
/// Safe read-only content access for duplicate hashing. Implementations must open files without
/// following reparse points or recalling cloud-only placeholders, and verify live handle metadata
/// against <paramref name="expectedFacts"/> before returning a stream.
/// </summary>
public interface IFileContentReader
{
    Stream? TryOpenVerifiedRead(string fullPath, FileFacts expectedFacts, out DuplicateSkipReason skipReason);
}

public sealed record DuplicateFileItem(
    string Id,
    string Name,
    string FullPath,
    string ParentDirectory,
    long Bytes,
    DateTimeOffset ModifiedUtc,
    FileIdentity Identity,
    int LinkCount,
    LargeFileCategory Category);

public sealed record DuplicateGroup(
    string GroupId,
    string Sha256Hex,
    long FileBytes,
    LargeFileCategory Category,
    IReadOnlyList<DuplicateFileItem> Files)
{
    public long WastedBytes => Files.Count > 1 ? (long)(Files.Count - 1) * FileBytes : 0;

    public long TotalBytes => (long)Files.Count * FileBytes;

    public static string MakeGroupId(string sha256Hex) =>
        "dup-" + sha256Hex[..Math.Min(16, sha256Hex.Length)];
}

public sealed record DuplicateFileScanOptions(long MinBytes = 1L * 1024 * 1024, int MaxGroups = 200);

public sealed record DuplicateFileScanProgress(
    DuplicateScanStage Stage,
    string CurrentPath,
    int FoldersScanned,
    int FilesScanned,
    int CandidatesProcessed,
    int CandidatesTotal,
    int GroupsFound,
    long WastedBytes);

public sealed record DuplicateFileSnapshot(
    string RootPath,
    long MinBytes,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    SpaceScanStatus Status,
    IReadOnlyList<DuplicateGroup> Groups,
    int TotalGroupCount,
    int TotalDuplicateFileCount,
    long TotalWastedBytes,
    int SkippedLinks,
    int SkippedCloudOnly,
    int SkippedInaccessible,
    int SkippedProtectedDirs,
    int SkippedChanged,
    int HardLinkDuplicates);

/// <summary>
/// Quick-selection helpers and fail-closed validation ensuring every duplicate group
/// retains at least one copy before recycling can be proposed.
/// </summary>
public static class DuplicateSelectionPolicy
{
    public static HashSet<string> SelectKeepOldest(IEnumerable<DuplicateGroup> groups) =>
        SelectExceptOne(groups, keepNewest: false);

    public static HashSet<string> SelectKeepNewest(IEnumerable<DuplicateGroup> groups) =>
        SelectExceptOne(groups, keepNewest: true);

    public static bool ValidateSelection(
        DuplicateFileSnapshot snapshot,
        IReadOnlySet<string> selectedPaths,
        out IReadOnlyList<string> invalidGroupIds)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(selectedPaths);

        var invalid = new List<string>();
        var validSelected = 0;

        foreach (var group in snapshot.Groups)
        {
            var selectedInGroup = 0;
            foreach (var file in group.Files)
            {
                if (selectedPaths.Contains(file.FullPath))
                {
                    selectedInGroup++;
                }
            }

            if (selectedInGroup == 0)
            {
                continue;
            }

            if (group.Files.Count < 2 || selectedInGroup >= group.Files.Count)
            {
                invalid.Add(group.GroupId);
            }
            else
            {
                validSelected += selectedInGroup;
            }
        }

        invalidGroupIds = invalid;
        return invalid.Count == 0 && validSelected > 0;
    }

    public static bool TryBuildRecycleTargets(
        DuplicateFileSnapshot snapshot,
        IReadOnlySet<string> selectedPaths,
        out IReadOnlyList<UserFileRecycleTarget> targets,
        out IReadOnlyDictionary<string, int> groupTotalCounts)
    {
        targets = [];
        groupTotalCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        if (snapshot is null || selectedPaths is null || selectedPaths.Count == 0)
        {
            return false;
        }

        var pathToEntry = new Dictionary<string, (DuplicateGroup Group, DuplicateFileItem Item)>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in snapshot.Groups)
        {
            foreach (var file in group.Files)
            {
                pathToEntry[file.FullPath] = (group, file);
            }
        }

        var builtTargets = new List<UserFileRecycleTarget>(selectedPaths.Count);
        var selectedPerGroup = new Dictionary<string, int>(StringComparer.Ordinal);
        var totals = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var path in selectedPaths)
        {
            if (!pathToEntry.TryGetValue(path, out var entry))
            {
                return false;
            }

            var (group, item) = entry;
            totals[group.GroupId] = group.Files.Count;
            selectedPerGroup[group.GroupId] = selectedPerGroup.GetValueOrDefault(group.GroupId) + 1;
            builtTargets.Add(new UserFileRecycleTarget(
                item.FullPath,
                item.Identity,
                item.Bytes,
                item.ModifiedUtc,
                group.GroupId));
        }

        foreach (var (groupId, selectedCount) in selectedPerGroup)
        {
            if (!totals.TryGetValue(groupId, out var totalCount)
                || totalCount < 2
                || selectedCount >= totalCount)
            {
                return false;
            }
        }

        targets = builtTargets;
        groupTotalCounts = totals;
        return builtTargets.Count > 0;
    }

    public static IReadOnlyList<UserFileRecycleTarget> CollectKeptSiblings(
        DuplicateFileSnapshot snapshot,
        IReadOnlySet<string> selectedPaths)
    {
        if (snapshot is null || selectedPaths is null || selectedPaths.Count == 0)
        {
            return [];
        }

        var kept = new List<UserFileRecycleTarget>();
        foreach (var group in snapshot.Groups)
        {
            var hasSelected = group.Files.Any(f => selectedPaths.Contains(f.FullPath));
            if (!hasSelected)
            {
                continue;
            }

            foreach (var file in group.Files)
            {
                if (!selectedPaths.Contains(file.FullPath))
                {
                    kept.Add(new UserFileRecycleTarget(
                        file.FullPath,
                        file.Identity,
                        file.Bytes,
                        file.ModifiedUtc,
                        group.GroupId));
                }
            }
        }

        return kept;
    }

    private static HashSet<string> SelectExceptOne(IEnumerable<DuplicateGroup> groups, bool keepNewest)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            if (group.Files.Count < 2)
            {
                continue;
            }

            var kept = (keepNewest
                    ? group.Files
                        .OrderByDescending(f => f.ModifiedUtc)
                        .ThenBy(f => f.FullPath.Length)
                        .ThenBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase)
                    : group.Files
                        .OrderBy(f => f.ModifiedUtc)
                        .ThenBy(f => f.FullPath.Length)
                        .ThenBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase))
                .First();

            foreach (var file in group.Files)
            {
                if (!string.Equals(file.FullPath, kept.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(file.FullPath);
                }
            }
        }

        return result;
    }
}
