using System.Security.Cryptography;
using System.Text;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Space;

public enum LargeFileCategory { All, Video, Archive, InstallerImage, Document, Other }

public sealed record LargeFileItem(
    string Id,
    string Name,
    string FullPath,
    string ParentDirectory,
    long Bytes,
    DateTimeOffset ModifiedUtc,
    FileIdentity Identity,
    int LinkCount,
    LargeFileCategory Category);

public sealed record LargeFileScanOptions(long MinBytes = 100L * 1024 * 1024, int MaxResults = 500);

public sealed record LargeFileScanProgress(
    string CurrentPath,
    int FilesScanned,
    int FoldersScanned,
    int MatchesFound,
    long MatchedBytes);

public sealed record LargeFileSnapshot(
    string RootPath,
    long MinBytes,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    SpaceScanStatus Status,
    IReadOnlyList<LargeFileItem> Items,
    int TotalMatchedCount,
    long TotalMatchedBytes,
    int SkippedLinks,
    int SkippedCloudOnly,
    int SkippedInaccessible,
    int SkippedProtectedDirs,
    int HardLinkDuplicates);

public enum UserFileRecycleSource { LargeFile, DuplicateFile }

public sealed record UserFileRecycleTarget(
    string FullPath,
    FileIdentity ExpectedIdentity,
    long ExpectedBytes,
    DateTimeOffset ExpectedModifiedUtc,
    string? DuplicateGroupId = null);

public enum RecycleFileOutcome { Recycled, Skipped, Failed, Cancelled }

public enum RecycleFileReason
{
    None,
    Missing,
    ProtectedPath,
    ReparsePoint,
    CloudOnly,
    IdentityMismatch,
    Modified,
    InUse,
    AccessDenied,
    RecycleBinUnsupported,
    Cancelled,
    Unreadable,
}

public sealed record RecycleFileResult(
    string FullPath,
    RecycleFileOutcome Outcome,
    RecycleFileReason Reason,
    long Bytes,
    long ReclaimedBytes);

public sealed record UserFileRecycleSummary(
    Guid OperationId,
    UserFileRecycleSource Source,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    bool Cancelled,
    IReadOnlyList<RecycleFileResult> Files,
    long RecycledBytes,
    long EstimatedReclaimedBytes,
    long? DiskFreeBefore,
    long? DiskFreeAfter);

/// <summary>
/// Moves validated local user files strictly to the Windows Recycle Bin.
/// Must fail closed (<see cref="RecycleFileReason.RecycleBinUnsupported"/>) instead of permanently deleting.
/// </summary>
public interface IRecycleBinMover
{
    RecycleFileOutcome TryMoveToRecycleBin(string fullPath, out RecycleFileReason reason);
    bool IsProtectedUserFilePath(string fullPath);
    long? TryGetVolumeFreeBytes(string fullPath);
    bool HasReparsePointOnPath(string fullPath);
    bool IsCloudOnly(string fullPath);
    RecycleFileOutcome TryMoveVerifiedToRecycleBin(string fullPath, FileFacts expected, out RecycleFileReason reason) =>
        TryMoveToRecycleBin(fullPath, out reason);

    RecycleFileOutcome TryMoveEmptyDirectoryToRecycleBin(string fullPath, out RecycleFileReason reason)
    {
        reason = RecycleFileReason.RecycleBinUnsupported;
        return RecycleFileOutcome.Skipped;
    }
}

public static class UserFileSafetyPolicy
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".ts", ".m2ts", ".mpg", ".mpeg",
    };

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".cab",
    };

    private static readonly HashSet<string> InstallerImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".iso", ".img", ".vhd", ".vhdx", ".vmdk", ".wim", ".esd",
    };

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".csv", ".txt", ".md", ".psd", ".ai",
    };

    private static readonly HashSet<string> ProtectedSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "$RECYCLE.BIN",
        "System Volume Information",
        "Recovery",
        "Config.Msi",
        ".git",
    };

    public static string MakeFileId(string fullPath)
    {
        var normalized = (fullPath ?? "").ToLowerInvariant();
        return "uf-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
    }

    public static LargeFileCategory ClassifyCategory(string fileName)
    {
        var ext = Path.GetExtension(fileName ?? "");
        if (string.IsNullOrEmpty(ext))
        {
            return LargeFileCategory.Other;
        }

        if (VideoExtensions.Contains(ext)) return LargeFileCategory.Video;
        if (ArchiveExtensions.Contains(ext)) return LargeFileCategory.Archive;
        if (InstallerImageExtensions.Contains(ext)) return LargeFileCategory.InstallerImage;
        if (DocumentExtensions.Contains(ext)) return LargeFileCategory.Document;
        return LargeFileCategory.Other;
    }

    public static bool IsProtectedPath(string? fullPath, IReadOnlyList<string> protectedPrefixes)
    {
        if (!TryNormalizeLocalPath(fullPath, out var normalized))
        {
            return true;
        }

        if (IsDriveRoot(normalized))
        {
            return true;
        }

        return MatchesProtectedRule(normalized, protectedPrefixes);
    }

    public static bool IsProtectedDirectory(string? dirPath, IReadOnlyList<string> protectedPrefixes)
    {
        if (!TryNormalizeLocalPath(dirPath, out var normalized))
        {
            return true;
        }

        // Fixed drive roots (e.g. C:\) are allowed as scan roots; protected subtrees beneath them are skipped.
        if (IsDriveRoot(normalized))
        {
            return false;
        }

        return MatchesProtectedRule(normalized, protectedPrefixes);
    }

    public static bool TryNormalizeLocalPath(string? path, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || path.Any(char.IsControl)
            || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        try
        {
            var full = Path.GetFullPath(path);
            if (Uri.TryCreate(full, UriKind.Absolute, out var uri) && uri.IsUnc)
            {
                return false;
            }

            var root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            {
                normalized = full;
                return true;
            }

            normalized = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return normalized.Length > 0;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsDriveRoot(string normalized)
    {
        var root = Path.GetPathRoot(normalized);
        return !string.IsNullOrEmpty(root) && string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesProtectedRule(string normalized, IReadOnlyList<string> protectedPrefixes)
    {
        foreach (var rawPrefix in protectedPrefixes)
        {
            if (string.IsNullOrWhiteSpace(rawPrefix) || !TryNormalizeLocalPath(rawPrefix, out var prefix))
            {
                continue;
            }

            if (IsDriveRoot(prefix))
            {
                continue;
            }

            if (string.Equals(normalized, prefix, StringComparison.OrdinalIgnoreCase)
                || normalized.StartsWith(prefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var root = Path.GetPathRoot(normalized) ?? "";
        var relative = normalized.Length > root.Length ? normalized[root.Length..] : "";
        if (relative.Length > 0)
        {
            var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments)
            {
                if (ProtectedSegments.Contains(segment))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
