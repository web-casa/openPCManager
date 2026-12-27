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

/// <summary>Handle-verified restoration and directory containment for quarantine operations.</summary>
public interface IFileRestorer
{
    RestoreResult RestoreVerified(
        string sourcePayloadPath, string destinationPath, string expectedSha256,
        DateTime originalModifiedUtc, string originalDaclSddl, CleanScope? scope,
        CancellationToken cancel = default);

    /// <summary>
    /// Pins every ancestor segment through <paramref name="directoryPath"/> without FILE_SHARE_DELETE,
    /// rejecting links and paths outside <paramref name="scope"/>. Returns null with
    /// <paramref name="notFound"/> set only when the path is inside scope and does not exist yet.
    /// When <paramref name="forDelete"/> is true, the leaf handle also requests DeleteAccess so
    /// deletion can reuse the exact pinned handle without reopening.
    /// </summary>
    IDisposable? PinVerifiedDirectory(string directoryPath, CleanScope? scope, out bool notFound, bool forDelete = false);

    /// <summary>
    /// Deletes a quarantine entry directory and its contents by handle without following any link,
    /// requiring the directory and every descendant to stay inside <paramref name="scope"/>.
    /// When <paramref name="pinnedEntry"/> is supplied from <see cref="PinVerifiedDirectory"/> with
    /// <c>forDelete: true</c>, the exact pinned leaf handle is deleted without reopening.
    /// </summary>
    bool DeleteVerifiedEntryDirectory(string entryDirectoryPath, CleanScope? scope, IDisposable? pinnedEntry = null);

    /// <summary>
    /// Pins <paramref name="locksDirectory"/> without FILE_SHARE_DELETE, opens <paramref name="lockFileName"/>
    /// exclusively without DeleteOnClose, verifies it is not a link and lies inside <paramref name="scope"/>,
    /// and deletes the lock file by handle only when the returned handle is disposed.
    /// Returns null only when already locked (or missing and <paramref name="createLocksDir"/> is false).
    /// </summary>
    IDisposable? TryAcquireVerifiedLock(string locksDirectory, string lockFileName, CleanScope? scope, bool createLocksDir);

    /// <summary>
    /// Checks whether <paramref name="lockFileName"/> inside <paramref name="locksDirectory"/> is held,
    /// rejecting unsafe directories or reparse points without deleting anything.
    /// </summary>
    bool IsVerifiedLockHeld(string locksDirectory, string lockFileName, CleanScope? scope);

    /// <summary>
    /// Creates a new file exclusively (<c>CreateNew</c>) without following links, verifies it has a
    /// single link inside <paramref name="scope"/>, writes and flushes all bytes, or deletes it by handle on failure.
    /// </summary>
    void WriteVerifiedNewFile(string path, byte[] content, CleanScope? scope);

    /// <summary>
    /// Opens an existing file without following links or recalling cloud placeholders, verifies it
    /// resides inside <paramref name="scope"/>, and reads up to <paramref name="maxBytes"/> bytes by handle.
    /// </summary>
    byte[]? ReadVerifiedFile(string path, CleanScope? scope, int maxBytes = 1024 * 1024);

    /// <summary>
    /// Opens an existing file without following links or recalling cloud placeholders, verifies it
    /// resides inside <paramref name="scope"/>, and returns a read stream bound to that exact handle.
    /// </summary>
    Stream? OpenVerifiedReadStream(string path, CleanScope? scope);

    /// <summary>
    /// Walks <paramref name="directoryPath"/> without following any link, verifying every directory
    /// and file resides inside <paramref name="scope"/>, and returns total file bytes or null if unsafe.
    /// </summary>
    long? MeasureVerifiedDirectoryBytes(string directoryPath, CleanScope? scope);
}

/// <summary>
/// Safety wall restricting destructive operations either to a validated test directory inside the
/// trusted temp folder or to an explicit set of low-risk rules in the current user's profile.
/// </summary>
public sealed class CleanScope
{
    public const string TestRootMarkerFileName = ".openpcmanager-test-root";
    public static readonly byte[] TestRootMarkerBytes = "openpcmanager-test-root-v1"u8.ToArray();

    private readonly string _allowedRoot;
    private readonly Func<string, string?> _canonicalize;
    private readonly bool _realUserMode;
    private readonly Func<string, string?>? _canonicalKnownFolder;
    private readonly IReadOnlyList<ScanRule>? _allowedRules;
    private readonly string? _journalDir;
    private readonly string? _quarantineDir;
    private readonly string? _startupBackupsDir;
    private readonly string? _puaBackupDir;
    private readonly string? _leftoverBackupsDir;
    private readonly string? _hardeningBackupsDir;
    private readonly string? _contextMenuBackupsDir;

    private CleanScope(string allowedRoot, Func<string, string?> canonicalize)
    {
        _allowedRoot = allowedRoot;
        _canonicalize = canonicalize;
    }

    private CleanScope(
        string allowedRoot, Func<string, string?> canonicalize, Func<string, string?> canonicalKnownFolder,
        IReadOnlyList<ScanRule> allowedRules, string journalDir, string quarantineDir, string? startupBackupsDir,
        string? puaBackupDir, string? leftoverBackupsDir, string? hardeningBackupsDir = null, string? contextMenuBackupsDir = null)
    {
        _allowedRoot = allowedRoot;
        _canonicalize = canonicalize;
        _realUserMode = true;
        _canonicalKnownFolder = canonicalKnownFolder;
        _allowedRules = allowedRules;
        _journalDir = journalDir;
        _quarantineDir = quarantineDir;
        _startupBackupsDir = startupBackupsDir;
        _puaBackupDir = puaBackupDir;
        _leftoverBackupsDir = leftoverBackupsDir;
        _hardeningBackupsDir = hardeningBackupsDir;
        _contextMenuBackupsDir = contextMenuBackupsDir;
    }

    public string AllowedRoot => _allowedRoot;
    public bool IsRealUserMode => _realUserMode;

    public static CleanScope ForValidatedTestRoot(
        string constructedRoot, Func<string, string?> canonicalize, Func<string, CleanScope, byte[]?> readVerifiedMarker)
    {
        ArgumentNullException.ThrowIfNull(readVerifiedMarker);
        var scope = OnlyUnder(constructedRoot, canonicalize);
        var tempRoot = ResolveKnown(TrustedTempRoot(), canonicalize)
            ?? throw new InvalidOperationException("Could not resolve the trusted temp root.");
        if (!IsStrictlyUnder(scope.AllowedRoot, tempRoot))
        {
            throw new InvalidOperationException("A test root must reside strictly inside the system temp folder.");
        }

        var markerPath = Path.Combine(scope.AllowedRoot, TestRootMarkerFileName);
        var markerBytes = readVerifiedMarker(markerPath, scope);
        if (markerBytes is null || !markerBytes.AsSpan().SequenceEqual(TestRootMarkerBytes))
        {
            throw new InvalidOperationException("The test root is missing a valid ownership marker file.");
        }

        return scope;
    }

    public static CleanScope ForRealUser(
        Func<string, string?> knownFolder, IReadOnlyList<ScanRule> allowedRules,
        string journalDir, string quarantineDir, Func<string, string?> canonicalize,
        string? startupBackupsDir = null, string? puaBackupDir = null, string? leftoverBackupsDir = null,
        string? hardeningBackupsDir = null, string? contextMenuBackupsDir = null)
    {
        ArgumentNullException.ThrowIfNull(knownFolder);
        ArgumentNullException.ThrowIfNull(allowedRules);
        ArgumentNullException.ThrowIfNull(canonicalize);
        if (allowedRules.Count == 0)
        {
            throw new InvalidOperationException("At least one allowed cleanup rule is required.");
        }

        if (allowedRules.Any(r => r.Risk != Risk.Low))
        {
            throw new InvalidOperationException("Alpha 1 real-user cleanup allows low-risk rules only.");
        }

        var rawLocal = knownFolder("%LocalAppData%")
            ?? throw new InvalidOperationException("Could not resolve %LocalAppData%.");
        if (HasReparsePointOnExistingAncestors(rawLocal))
        {
            throw new InvalidOperationException("%LocalAppData% cannot be or sit beneath a link.");
        }

        var localAppData = Canonicalize(rawLocal, canonicalize)
            ?? throw new InvalidOperationException("Could not canonicalize %LocalAppData%.");
        var driveRoot = Path.GetPathRoot(localAppData)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(localAppData, driveRoot, StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(Extended(localAppData))
            || HasReparsePointOnPath(Extended(localAppData)))
        {
            throw new InvalidOperationException("%LocalAppData% is unsafe for real-user cleanup.");
        }

        var rawAppDataRoot = Path.Combine(rawLocal, "openPCManager");
        if (HasReparsePointOnExistingAncestors(rawAppDataRoot)
            || HasReparsePointOnExistingAncestors(journalDir)
            || HasReparsePointOnExistingAncestors(quarantineDir))
        {
            throw new InvalidOperationException("Journal and quarantine directories cannot be or sit beneath a link.");
        }

        var appDataRoot = Canonicalize(rawAppDataRoot, canonicalize)
            ?? throw new InvalidOperationException("Could not canonicalize the openPCManager data directory.");
        var canonicalJournal = Canonicalize(journalDir, canonicalize)
            ?? throw new InvalidOperationException("Could not canonicalize the journal directory.");
        var canonicalQuarantine = Canonicalize(quarantineDir, canonicalize)
            ?? throw new InvalidOperationException("Could not canonicalize the quarantine directory.");

        if (!IsStrictlyUnder(canonicalJournal, appDataRoot)
            || !IsStrictlyUnder(canonicalQuarantine, appDataRoot)
            || string.Equals(canonicalJournal, canonicalQuarantine, StringComparison.OrdinalIgnoreCase)
            || IsStrictlyUnder(canonicalJournal, canonicalQuarantine)
            || IsStrictlyUnder(canonicalQuarantine, canonicalJournal)
            || HasReparsePointOnExistingAncestors(canonicalJournal)
            || HasReparsePointOnExistingAncestors(canonicalQuarantine))
        {
            throw new InvalidOperationException("Journal and quarantine directories must be distinct, non-linked subdirectories under %LocalAppData%\\openPCManager.");
        }

        var canonicalTokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in new[] { "%LOCALAPPDATA%", "%APPDATA%", "%USERPROFILE%" })
        {
            if (knownFolder(token) is not { } raw || Canonicalize(raw, canonicalize) is not { } resolved)
            {
                continue;
            }

            var tokenDrive = Path.GetPathRoot(resolved)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(resolved, tokenDrive, StringComparison.OrdinalIgnoreCase)
                || HasReparsePointOnExistingAncestors(resolved))
            {
                continue;
            }

            canonicalTokens[token] = resolved;
        }

        if (!canonicalTokens.ContainsKey("%LOCALAPPDATA%"))
        {
            throw new InvalidOperationException("Could not resolve %LocalAppData% token.");
        }

        string? canonicalStartupBackups = null;
        if (startupBackupsDir is not null)
        {
            if (HasReparsePointOnExistingAncestors(startupBackupsDir))
            {
                throw new InvalidOperationException("Startup backups directory cannot be or sit beneath a link.");
            }

            canonicalStartupBackups = Canonicalize(startupBackupsDir, canonicalize)
                ?? throw new InvalidOperationException("Could not canonicalize the startup backups directory.");
            if (!IsStrictlyUnder(canonicalStartupBackups, appDataRoot)
                || string.Equals(canonicalStartupBackups, canonicalJournal, StringComparison.OrdinalIgnoreCase)
                || string.Equals(canonicalStartupBackups, canonicalQuarantine, StringComparison.OrdinalIgnoreCase)
                || IsStrictlyUnder(canonicalStartupBackups, canonicalJournal)
                || IsStrictlyUnder(canonicalJournal, canonicalStartupBackups)
                || IsStrictlyUnder(canonicalStartupBackups, canonicalQuarantine)
                || IsStrictlyUnder(canonicalQuarantine, canonicalStartupBackups)
                || HasReparsePointOnExistingAncestors(canonicalStartupBackups))
            {
                throw new InvalidOperationException("Startup backups directory must be a distinct, non-linked subdirectory under %LocalAppData%\\openPCManager.");
            }
        }

        string? canonicalPuaBackup = null;
        if (puaBackupDir is not null)
        {
            if (HasReparsePointOnExistingAncestors(puaBackupDir))
            {
                throw new InvalidOperationException("PUA backup directory cannot be or sit beneath a link.");
            }

            canonicalPuaBackup = Canonicalize(puaBackupDir, canonicalize)
                ?? throw new InvalidOperationException("Could not canonicalize the PUA backup directory.");
            if (!IsStrictlyUnder(canonicalPuaBackup, appDataRoot)
                || string.Equals(canonicalPuaBackup, canonicalJournal, StringComparison.OrdinalIgnoreCase)
                || string.Equals(canonicalPuaBackup, canonicalQuarantine, StringComparison.OrdinalIgnoreCase)
                || IsStrictlyUnder(canonicalPuaBackup, canonicalJournal)
                || IsStrictlyUnder(canonicalJournal, canonicalPuaBackup)
                || IsStrictlyUnder(canonicalPuaBackup, canonicalQuarantine)
                || IsStrictlyUnder(canonicalQuarantine, canonicalPuaBackup)
                || (canonicalStartupBackups is not null
                    && (string.Equals(canonicalPuaBackup, canonicalStartupBackups, StringComparison.OrdinalIgnoreCase)
                        || IsStrictlyUnder(canonicalPuaBackup, canonicalStartupBackups)
                        || IsStrictlyUnder(canonicalStartupBackups, canonicalPuaBackup)))
                || HasReparsePointOnExistingAncestors(canonicalPuaBackup))
            {
                throw new InvalidOperationException("PUA backup directory must be a distinct, non-linked subdirectory under %LocalAppData%\\openPCManager.");
            }
        }

        string? canonicalLeftoverBackups = null;
        if (leftoverBackupsDir is not null)
        {
            if (HasReparsePointOnExistingAncestors(leftoverBackupsDir))
            {
                throw new InvalidOperationException("Leftover backups directory cannot be or sit beneath a link.");
            }

            canonicalLeftoverBackups = Canonicalize(leftoverBackupsDir, canonicalize)
                ?? throw new InvalidOperationException("Could not canonicalize the leftover backups directory.");
            if (!IsStrictlyUnder(canonicalLeftoverBackups, appDataRoot)
                || string.Equals(canonicalLeftoverBackups, canonicalJournal, StringComparison.OrdinalIgnoreCase)
                || string.Equals(canonicalLeftoverBackups, canonicalQuarantine, StringComparison.OrdinalIgnoreCase)
                || IsStrictlyUnder(canonicalLeftoverBackups, canonicalJournal)
                || IsStrictlyUnder(canonicalJournal, canonicalLeftoverBackups)
                || IsStrictlyUnder(canonicalLeftoverBackups, canonicalQuarantine)
                || IsStrictlyUnder(canonicalQuarantine, canonicalLeftoverBackups)
                || (canonicalStartupBackups is not null
                    && (string.Equals(canonicalLeftoverBackups, canonicalStartupBackups, StringComparison.OrdinalIgnoreCase)
                        || IsStrictlyUnder(canonicalLeftoverBackups, canonicalStartupBackups)
                        || IsStrictlyUnder(canonicalStartupBackups, canonicalLeftoverBackups)))
                || (canonicalPuaBackup is not null
                    && (string.Equals(canonicalLeftoverBackups, canonicalPuaBackup, StringComparison.OrdinalIgnoreCase)
                        || IsStrictlyUnder(canonicalLeftoverBackups, canonicalPuaBackup)
                        || IsStrictlyUnder(canonicalPuaBackup, canonicalLeftoverBackups)))
                || HasReparsePointOnExistingAncestors(canonicalLeftoverBackups))
            {
                throw new InvalidOperationException("Leftover backups directory must be a distinct, non-linked subdirectory under %LocalAppData%\\openPCManager.");
            }
        }

        var existingStores = new List<string> { canonicalJournal, canonicalQuarantine };
        if (canonicalStartupBackups is not null) existingStores.Add(canonicalStartupBackups);
        if (canonicalPuaBackup is not null) existingStores.Add(canonicalPuaBackup);
        if (canonicalLeftoverBackups is not null) existingStores.Add(canonicalLeftoverBackups);

        static string? ValidateExtraStore(string? rawDir, string label, string appDataRoot, Func<string, string?> canonicalize, List<string> existing)
        {
            if (rawDir is null)
            {
                return null;
            }

            if (HasReparsePointOnExistingAncestors(rawDir))
            {
                throw new InvalidOperationException($"{label} directory cannot be or sit beneath a link.");
            }

            var resolved = Canonicalize(rawDir, canonicalize)
                ?? throw new InvalidOperationException($"Could not canonicalize the {label} directory.");
            if (!IsStrictlyUnder(resolved, appDataRoot)
                || existing.Any(e => string.Equals(resolved, e, StringComparison.OrdinalIgnoreCase)
                    || IsStrictlyUnder(resolved, e)
                    || IsStrictlyUnder(e, resolved))
                || HasReparsePointOnExistingAncestors(resolved))
            {
                throw new InvalidOperationException($"{label} directory must be a distinct, non-linked subdirectory under %LocalAppData%\\openPCManager.");
            }

            existing.Add(resolved);
            return resolved;
        }

        var canonicalHardeningBackups = ValidateExtraStore(hardeningBackupsDir, "Hardening backups", appDataRoot, canonicalize, existingStores);
        var canonicalContextMenuBackups = ValidateExtraStore(contextMenuBackupsDir, "Context-menu backups", appDataRoot, canonicalize, existingStores);

        string? CanonicalLookup(string token) =>
            canonicalTokens.TryGetValue(token, out var value) ? value : null;

        return new CleanScope(localAppData, canonicalize, CanonicalLookup, [.. allowedRules], canonicalJournal, canonicalQuarantine,
            canonicalStartupBackups, canonicalPuaBackup, canonicalLeftoverBackups, canonicalHardeningBackups, canonicalContextMenuBackups);
    }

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

    /// <summary>
    /// Checks whether <paramref name="path"/> is a valid target for restoring a quarantined file.
    /// In real-user mode, never permits restoring into openPCManager's journal or quarantine folders.
    /// </summary>
    public bool AllowsRestoreTarget(string path)
    {
        if (!Contains(path))
        {
            return false;
        }

        if (!_realUserMode)
        {
            return true;
        }

        var candidate = Canonicalize(StripExtended(path), _canonicalize);
        if (candidate is null)
        {
            return false;
        }

        if (IsInternalStorePath(candidate))
        {
            return false;
        }

        return true;
    }

    /// <summary>Returns true when <paramref name="path"/> falls inside openPCManager's own journal, quarantine, or backup stores.</summary>
    public bool IsInternalStorePath(string path)
    {
        if (!_realUserMode || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        var candidate = Canonicalize(StripExtended(path), _canonicalize);
        if (candidate is null)
        {
            return false;
        }

        return (_journalDir is not null && IsEqualOrUnder(candidate, _journalDir))
            || (_quarantineDir is not null && IsEqualOrUnder(candidate, _quarantineDir))
            || (_startupBackupsDir is not null && IsEqualOrUnder(candidate, _startupBackupsDir))
            || (_puaBackupDir is not null && IsEqualOrUnder(candidate, _puaBackupDir))
            || (_leftoverBackupsDir is not null && IsEqualOrUnder(candidate, _leftoverBackupsDir))
            || (_hardeningBackupsDir is not null && IsEqualOrUnder(candidate, _hardeningBackupsDir))
            || (_contextMenuBackupsDir is not null && IsEqualOrUnder(candidate, _contextMenuBackupsDir));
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

        if (_realUserMode)
        {
            if (AlwaysForbiddenSystemAndPersonalSubtrees(_canonicalize).Any(f => IsEqualOrUnder(candidate, f)))
            {
                return false;
            }

            if ((_journalDir is not null && IsEqualOrUnder(candidate, _journalDir))
                || (_quarantineDir is not null && IsEqualOrUnder(candidate, _quarantineDir))
                || (_startupBackupsDir is not null && IsEqualOrUnder(candidate, _startupBackupsDir))
                || (_puaBackupDir is not null && IsEqualOrUnder(candidate, _puaBackupDir))
                || (_leftoverBackupsDir is not null && IsEqualOrUnder(candidate, _leftoverBackupsDir))
                || (_hardeningBackupsDir is not null && IsEqualOrUnder(candidate, _hardeningBackupsDir))
                || (_contextMenuBackupsDir is not null && IsEqualOrUnder(candidate, _contextMenuBackupsDir)))
            {
                return true;
            }

            return _allowedRules is not null
                && _canonicalKnownFolder is not null
                && _allowedRules.Any(r => Scanner.Reaches(r, _canonicalKnownFolder, candidate));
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

    private static bool HasReparsePointOnExistingAncestors(string path)
    {
        var current = Extended(path);
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(current) || File.Exists(current))
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }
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

    private static IEnumerable<string> AlwaysForbiddenSystemAndPersonalSubtrees(Func<string, string?>? canonicalize)
    {
        Environment.SpecialFolder[] folders =
        [
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.CommonProgramFilesX86,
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

    private static IEnumerable<string> AlwaysForbiddenSubtrees(Func<string, string?>? canonicalize)
    {
        foreach (var path in AlwaysForbiddenSystemAndPersonalSubtrees(canonicalize))
        {
            yield return path;
        }

        if (ResolveKnown(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), canonicalize) is { } roaming)
        {
            yield return roaming;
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
