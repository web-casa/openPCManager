using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Clean;

public enum CleanOutcome { Deleted, Quarantined, Skipped, Failed, Cancelled }

public enum CleanReason
{
    None,
    Link,
    CloudOnly,
    OutsideRule,
    TooNew,
    Changed,
    Vanished,
    InUse,
    AccessDenied,
    ReadOnly,
    HasExtraStreams,
    QuarantineFailed,
    InsufficientSpace,
    ScopeBlocked,
    Unreadable,
    Cancelled,
}

public sealed record CleanFileOutcome(CleanOutcome Outcome, CleanReason Reason, int ActualLinks = 0, long ActualBytes = 0);

public sealed record QuarantineFileOutcome(
    CleanOutcome Outcome, CleanReason Reason, string? Sha256 = null, int ActualLinks = 0, long ActualBytes = 0);

public sealed record FileCleanResult(
    string RuleId, string Path, CleanAction RequestedAction, CleanOutcome Outcome, CleanReason Reason,
    long Bytes, long ReclaimedBytes, string? QuarantineId = null, string? Sha256 = null);

public sealed record CleanProgress(string RuleId, int Completed, int Total, long ProcessedBytes);

public sealed record CleanSummary(
    Guid OperationId, Guid ScanId, string PlanId, DateTimeOffset StartedAt, DateTimeOffset FinishedAt,
    bool Cancelled, long ProcessedBytes, long EstimatedReclaimedBytes, long? DiskFreeBefore, long? DiskFreeAfter,
    IReadOnlyList<FileCleanResult> Files)
{
    public long? DiskFreeGain => DiskFreeBefore is { } before && DiskFreeAfter is { } after ? Math.Max(0, after - before) : null;
}

/// <summary>
/// Write-capable file operations, strictly separate from <see cref="IFileReader"/> so the scanner
/// never receives delete capability.
/// </summary>
public interface IFileCleaner
{
    CleanFileOutcome DeleteVerified(string path, FileFacts expected, DateTime? maxModifiedUtc);

    QuarantineFileOutcome QuarantineVerified(
        string path, FileFacts expected, DateTime? maxModifiedUtc,
        string destinationPayloadPath, Action<string, string> onPayloadReady);

    long? AvailableFreeBytes(string path);
}

/// <summary>Handle-verified restoration from quarantine, pinning parent directories and rolling back by handle.</summary>
public interface IFileRestorer
{
    RestoreResult RestoreVerified(
        string sourcePayloadPath, string destinationPath, string expectedSha256,
        DateTime originalModifiedUtc, string originalDaclSddl, CleanScope? scope);
}

/// <summary>
/// Safety wall restricting destructive operations to an explicitly constructed test directory
/// while Stage 3 recovery scenarios are being verified.
/// </summary>
public sealed class CleanScope
{
    private readonly string _allowedRoot;
    private readonly Func<string, string?> _canonicalize;

    private CleanScope(string allowedRoot, Func<string, string?> canonicalize)
    {
        _allowedRoot = allowedRoot;
        _canonicalize = canonicalize;
    }

    public string AllowedRoot => _allowedRoot;

    public static CleanScope OnlyUnder(string constructedRoot, Func<string, string?> canonicalize)
    {
        ArgumentNullException.ThrowIfNull(canonicalize);
        if (string.IsNullOrWhiteSpace(constructedRoot) || !Path.IsPathFullyQualified(constructedRoot))
        {
            throw new InvalidOperationException("A fully qualified test directory is required.");
        }

        var full = Canonicalize(constructedRoot, canonicalize)
            ?? throw new InvalidOperationException("The clean scope directory could not be canonicalized.");
        var driveRoot = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(full, driveRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("A drive root cannot be used as a clean scope.");
        }

        var tempRoot = ResolveKnown(TrustedTempRoot(), canonicalize);
        if (tempRoot is not null && (string.Equals(full, tempRoot, StringComparison.OrdinalIgnoreCase) || IsStrictlyUnder(tempRoot, full)))
        {
            throw new InvalidOperationException("The temp root or its ancestors cannot be used as a clean scope.");
        }

        var insideTemp = tempRoot is not null && IsStrictlyUnder(full, tempRoot);

        foreach (var forbidden in AlwaysForbiddenSubtrees(canonicalize))
        {
            if (IsEqualOrUnder(full, forbidden) || IsStrictlyUnder(forbidden, full))
            {
                throw new InvalidOperationException($"'{forbidden}', its ancestors, and its subdirectories cannot be used as a clean scope.");
            }
        }

        // UserProfile and LocalApplicationData hold real user data; neither they, their ancestors,
        // nor their subdirectories may be used unless strictly inside the system temp folder.
        foreach (var profileRoot in ProfileSubtrees(canonicalize))
        {
            if (IsStrictlyUnder(profileRoot, full) || (!insideTemp && IsEqualOrUnder(full, profileRoot)))
            {
                throw new InvalidOperationException($"'{profileRoot}', its ancestors, and its subdirectories cannot be used as a clean scope.");
            }
        }

        var extended = Extended(full);
        if (!Directory.Exists(extended))
        {
            throw new InvalidOperationException("The clean scope directory must already exist.");
        }

        if (HasReparsePointOnPath(extended))
        {
            throw new InvalidOperationException("The clean scope directory cannot be or sit beneath a link.");
        }

        return new CleanScope(full, canonicalize);
    }

    public bool Contains(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        var candidate = StripExtended(path);
        if (candidate.Contains('/') || candidate.Split('\\').Any(part => part is "." or ".."))
        {
            return false;
        }

        var colonAfter = candidate.Length >= 2 && candidate[1] == ':' ? 2 : 0;
        if (candidate.IndexOf(':', colonAfter) >= 0)
        {
            return false;
        }

        if (_canonicalize is not null)
        {
            var resolved = Canonicalize(candidate, _canonicalize);
            if (resolved is null)
            {
                return false;
            }

            candidate = resolved;
        }

        if (!candidate.StartsWith(_allowedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (AlwaysForbiddenSubtrees(_canonicalize).Any(f => IsEqualOrUnder(candidate, f)))
        {
            return false;
        }

        var tempRoot = ResolveKnown(TrustedTempRoot(), _canonicalize);
        var insideTemp = tempRoot is not null && IsStrictlyUnder(candidate, tempRoot);
        return insideTemp || !ProfileSubtrees(_canonicalize).Any(p => IsEqualOrUnder(candidate, p));
    }

    private static string TrustedTempRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp");

    private static string? Canonicalize(string path, Func<string, string?>? canonicalize)
    {
        var normalized = Normalize(path);
        if (normalized is null)
        {
            return null;
        }

        if (canonicalize is null)
        {
            return normalized;
        }

        var resolved = canonicalize(normalized);
        return resolved is null ? null : StripExtended(resolved).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string? ResolveKnown(string path, Func<string, string?>? canonicalize)
    {
        var normalized = Normalize(path);
        if (normalized is null)
        {
            return null;
        }

        if (canonicalize is not null && (Directory.Exists(Extended(normalized)) || File.Exists(Extended(normalized))))
        {
            if (canonicalize(normalized) is { } resolved)
            {
                return StripExtended(resolved).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }

        return normalized;
    }

    private static string StripExtended(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path[8..]
        : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
        : path;

    private static bool IsEqualOrUnder(string path, string root) =>
        string.Equals(path, root, StringComparison.OrdinalIgnoreCase) || IsStrictlyUnder(path, root);

    private static bool IsStrictlyUnder(string path, string root) =>
        path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string? Normalize(string path) =>
        string.IsNullOrWhiteSpace(path)
            ? null
            : Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string Extended(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + path;

    private static bool HasReparsePointOnPath(string extendedDirectory)
    {
        var current = extendedDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            var attrs = File.GetAttributes(current);
            if (attrs.HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }

        return false;
    }

    private static IEnumerable<string> AlwaysForbiddenSubtrees(Func<string, string?>? canonicalize)
    {
        Environment.SpecialFolder[] folders =
        [
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.CommonProgramFilesX86,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.Favorites,
            Environment.SpecialFolder.StartMenu,
            Environment.SpecialFolder.Startup,
        ];

        foreach (var folder in folders)
        {
            if (ResolveKnown(Environment.GetFolderPath(folder), canonicalize) is { } path)
            {
                yield return path;
            }
        }
    }

    private static IEnumerable<string> ProfileSubtrees(Func<string, string?>? canonicalize)
    {
        Environment.SpecialFolder[] folders =
        [
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.LocalApplicationData,
        ];

        foreach (var folder in folders)
        {
            if (ResolveKnown(Environment.GetFolderPath(folder), canonicalize) is { } path)
            {
                yield return path;
            }
        }
    }
}
