using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Space;

public enum ImageHashAlgorithm
{
    DHash,
    AHash,
}

public sealed record ImageHashEntry(
    string FullPath,
    string Name,
    string ParentDirectory,
    long Bytes,
    DateTimeOffset ModifiedUtc,
    ulong Hash,
    ImageHashAlgorithm Algorithm,
    int Width = 0,
    int Height = 0,
    FileIdentity Identity = default);

public sealed record SimilarImageGroup(
    string GroupId,
    ImageHashAlgorithm Algorithm,
    int MaxDistance,
    IReadOnlyList<ImageHashEntry> Images)
{
    public long TotalBytes => Images.Sum(i => Math.Max(0L, i.Bytes));

    public long ReclaimableBytes =>
        Images.Count > 1 ? TotalBytes - Images.Max(i => Math.Max(0L, i.Bytes)) : 0;

    public static string MakeGroupId(ImageHashAlgorithm algorithm, ulong anchorHash) =>
        $"sim-{algorithm.ToString().ToLowerInvariant()}-{anchorHash:x16}";
}

public sealed record SimilarImageScanOptions(
    ImageHashAlgorithm Algorithm = ImageHashAlgorithm.DHash,
    int MaxHammingDistance = 6,
    int MaxFiles = 5000,
    int MaxGroups = 200,
    long MinBytes = 1);

public sealed record SimilarImageScanProgress(
    string CurrentPath,
    int FilesScanned,
    int ImagesHashed,
    int GroupsFound);

public sealed record SimilarImageScanResult(
    string RootPath,
    ImageHashAlgorithm Algorithm,
    int MaxHammingDistance,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    SpaceScanStatus Status,
    IReadOnlyList<SimilarImageGroup> Groups,
    int TotalGroupCount,
    int ImagesHashed,
    int SkippedLinks,
    int SkippedCloudOnly,
    int SkippedInaccessible,
    int SkippedUnsupported,
    int SkippedProtectedDirs,
    bool HitMaxFilesCap);

/// <summary>
/// Strictly read-only perceptual image similarity scanner. Skips reparse points, cloud-only
/// placeholders, and protected directories, and honors <see cref="CancellationToken"/>.
/// </summary>
public interface ISimilarImageScanner
{
    SimilarImageScanResult Scan(
        string rootPath,
        SimilarImageScanOptions? options = null,
        CancellationToken cancel = default,
        IProgress<SimilarImageScanProgress>? progress = null);

    ulong? ComputeHash(
        string filePath,
        ImageHashAlgorithm algorithm = ImageHashAlgorithm.DHash,
        CancellationToken cancel = default);
}

/// <summary>
/// Enforces the safety defaults for similar-image review:
/// 0 copies checked by default, and at least 1 copy must always remain unchecked per group.
/// </summary>
public static class SimilarImageSelectionPolicy
{
    public static HashSet<string> CreateDefaultSelection() =>
        new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> GetDefaultCheckedPaths(SimilarImageScanResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return [];
    }

    public static bool CanToggleSelection(
        SimilarImageGroup group,
        IReadOnlySet<string> currentSelection,
        string candidatePath,
        bool isSelecting)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(currentSelection);

        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            return false;
        }

        if (!isSelecting)
        {
            return true;
        }

        if (group.Images.Count < 2)
        {
            return false;
        }

        var inGroup = false;
        var wouldBeSelected = 0;
        foreach (var image in group.Images)
        {
            var isCandidate = string.Equals(image.FullPath, candidatePath, StringComparison.OrdinalIgnoreCase);
            if (isCandidate)
            {
                inGroup = true;
                wouldBeSelected++;
            }
            else if (currentSelection.Contains(image.FullPath))
            {
                wouldBeSelected++;
            }
        }

        return inGroup && wouldBeSelected < group.Images.Count;
    }

    /// <summary>
    /// Explicit opt-in helper that selects every image in each group except the single best copy
    /// (highest pixel count, then largest bytes, then oldest modified time, then shortest path).
    /// </summary>
    public static HashSet<string> SelectKeepBest(IEnumerable<SimilarImageGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            if (group.Images.Count < 2)
            {
                continue;
            }

            var kept = group.Images
                .OrderByDescending(i => (long)Math.Max(0, i.Width) * Math.Max(0, i.Height))
                .ThenByDescending(i => i.Bytes)
                .ThenBy(i => i.ModifiedUtc)
                .ThenBy(i => i.FullPath.Length)
                .ThenBy(i => i.FullPath, StringComparer.OrdinalIgnoreCase)
                .First();

            foreach (var image in group.Images)
            {
                if (!string.Equals(image.FullPath, kept.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    selected.Add(image.FullPath);
                }
            }
        }

        return selected;
    }

    /// <summary>
    /// Fail-closed validation ensuring selection is non-empty, contains only known scanned images,
    /// and never selects every copy in any group (always keeps &gt;= 1 copy per group).
    /// </summary>
    public static bool ValidateSelection(
        SimilarImageScanResult result,
        IReadOnlySet<string> selectedPaths,
        out IReadOnlyList<string> invalidGroupIds)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(selectedPaths);

        var invalid = new List<string>();
        if (selectedPaths.Count == 0)
        {
            invalidGroupIds = invalid;
            return false;
        }

        var knownPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validSelected = 0;

        foreach (var group in result.Groups)
        {
            var selectedInGroup = 0;
            foreach (var image in group.Images)
            {
                knownPaths.Add(image.FullPath);
                if (selectedPaths.Contains(image.FullPath))
                {
                    selectedInGroup++;
                }
            }

            if (selectedInGroup == 0)
            {
                continue;
            }

            if (group.Images.Count < 2 || selectedInGroup >= group.Images.Count)
            {
                invalid.Add(group.GroupId);
            }
            else
            {
                validSelected += selectedInGroup;
            }
        }

        var hasUnknownPath = false;
        foreach (var path in selectedPaths)
        {
            if (!knownPaths.Contains(path))
            {
                hasUnknownPath = true;
                break;
            }
        }

        invalidGroupIds = invalid;
        return !hasUnknownPath && invalid.Count == 0 && validSelected > 0;
    }
}
