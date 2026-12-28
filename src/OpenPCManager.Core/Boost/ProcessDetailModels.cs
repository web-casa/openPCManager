namespace OpenPCManager.Core.Boost;

/// <summary>Read-only snapshot of detailed metadata for a single running process.</summary>
public sealed record ProcessDetailInfo(
    int Pid,
    int ParentPid,
    string ImageName,
    string? ExecutablePath,
    string? CommandLine,
    string? ParentImageName,
    string? SignatureStatus,
    DateTimeOffset? StartTimeUtc,
    long WorkingSetBytes,
    bool IsProtected);

/// <summary>Read-only inspector for single-process metadata, command line, and offline signature status.</summary>
public interface IProcessDetailInspector
{
    ProcessDetailInfo? Inspect(int pid, CancellationToken cancel = default);
}

/// <summary>Pure helper functions for building and traversing process parent/child relationships.</summary>
public static class ProcessTreeHelper
{
    public static IReadOnlyDictionary<int, IReadOnlyList<int>> BuildChildMap(
        IReadOnlyList<(int Pid, int ParentPid)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var map = new Dictionary<int, List<int>>();
        var seen = new Dictionary<int, HashSet<int>>();

        foreach (var (pid, parentPid) in entries)
        {
            if (pid <= 0 || parentPid <= 0 || pid == parentPid)
            {
                continue;
            }

            if (!map.TryGetValue(parentPid, out var children))
            {
                children = [];
                map[parentPid] = children;
                seen[parentPid] = [];
            }

            if (seen[parentPid].Add(pid))
            {
                children.Add(pid);
            }
        }

        var result = new Dictionary<int, IReadOnlyList<int>>(map.Count);
        foreach (var (parentPid, children) in map)
        {
            result[parentPid] = children;
        }

        return result;
    }

    public static IReadOnlyList<int> GetAncestors(
        int pid,
        IReadOnlyDictionary<int, int> parentMap,
        int maxDepth = 64)
    {
        ArgumentNullException.ThrowIfNull(parentMap);

        if (pid <= 0 || maxDepth <= 0)
        {
            return [];
        }

        var ancestors = new List<int>();
        var visited = new HashSet<int> { pid };
        var current = pid;

        while (ancestors.Count < maxDepth
            && parentMap.TryGetValue(current, out var parent)
            && parent > 0
            && visited.Add(parent))
        {
            ancestors.Add(parent);
            current = parent;
        }

        return ancestors;
    }
}
