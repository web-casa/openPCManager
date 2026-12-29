namespace OpenPCManager.Core.Tools;

/// <summary>
/// Target scope for Windows <c>PATH</c> environment variable inspection and backup.
/// </summary>
public enum EnvPathScope
{
    User,
    Machine,
}

/// <summary>
/// Outcome of safely probing a single fully-qualified <c>PATH</c> directory without conflating
/// permission, offline-network, or unmounted-drive errors with a truly missing directory.
/// </summary>
public enum EnvPathDirectoryProbeResult
{
    Exists,
    NotFound,
    AccessDenied,
    UnmountedDrive,
    NetworkPath,
}

/// <summary>
/// Diagnostic flags reported for an individual <c>PATH</c> entry.
/// </summary>
[Flags]
public enum EnvPathEntryIssue
{
    None = 0,
    MissingDirectory = 1 << 0,
    Duplicate = 1 << 1,
    RelativePath = 1 << 2,
    AccessDenied = 1 << 3,
    NetworkPath = 1 << 4,
    UnmountedDrive = 1 << 5,
    UnexpandedVariable = 1 << 6,
}

/// <summary>
/// Read-only diagnostic summary for a single entry in a <c>PATH</c> variable.
/// </summary>
public sealed record EnvPathEntryInfo(
    int Index,
    string RawValue,
    string ExpandedValue,
    string NormalizedValue,
    EnvPathEntryIssue Issues)
{
    public bool HasIssues => Issues != EnvPathEntryIssue.None;

    /// <summary>
    /// True only for duplicates or confirmed-missing directories on ready local volumes.
    /// Entries with access-denied, network, unmounted-drive, unexpanded-variable, or relative-path
    /// flags are always preserved during automatic cleanup.
    /// </summary>
    public bool IsSafeAutoCleanCandidate =>
        !Issues.HasFlag(EnvPathEntryIssue.AccessDenied)
        && !Issues.HasFlag(EnvPathEntryIssue.NetworkPath)
        && !Issues.HasFlag(EnvPathEntryIssue.UnmountedDrive)
        && !Issues.HasFlag(EnvPathEntryIssue.UnexpandedVariable)
        && !Issues.HasFlag(EnvPathEntryIssue.RelativePath)
        && (Issues.HasFlag(EnvPathEntryIssue.Duplicate)
            || Issues.HasFlag(EnvPathEntryIssue.MissingDirectory));
}

/// <summary>
/// Full diagnostic report produced by analyzing a User or Machine <c>PATH</c> value.
/// </summary>
public sealed record EnvPathDiagnostics(
    EnvPathScope Scope,
    string RawPath,
    IReadOnlyList<EnvPathEntryInfo> Entries,
    DateTimeOffset AnalyzedAtUtc)
{
    public int MissingDirectoryCount => Entries.Count(e => e.Issues.HasFlag(EnvPathEntryIssue.MissingDirectory));
    public int DuplicateCount => Entries.Count(e => e.Issues.HasFlag(EnvPathEntryIssue.Duplicate));
    public int RelativePathCount => Entries.Count(e => e.Issues.HasFlag(EnvPathEntryIssue.RelativePath));
    public int IssueCount => Entries.Count(e => e.HasIssues);
}

/// <summary>
/// Snapshot record stored inside the atomic JSON backup file for <c>PATH</c> rollback.
/// </summary>
public sealed record EnvPathBackupRecord(
    int SchemaVersion,
    string BackupId,
    EnvPathScope Scope,
    string OriginalRawPath,
    DateTimeOffset CreatedAtUtc,
    string? Note = null);

/// <summary>
/// Container document written to the <c>PATH</c> backup JSON file.
/// </summary>
public sealed record EnvPathBackupStoreDocument(
    int SchemaVersion,
    IReadOnlyList<EnvPathBackupRecord> Records);

/// <summary>
/// Outcome of saving a <c>PATH</c> backup snapshot.
/// </summary>
public sealed record EnvPathBackupResult(
    bool Succeeded,
    string? BackupPath,
    EnvPathBackupRecord? Record,
    string? Error = null);

/// <summary>
/// Outcome of rolling back a <c>PATH</c> value from a validated backup record.
/// </summary>
public sealed record EnvPathRollbackResult(
    bool Succeeded,
    EnvPathScope Scope,
    string? RestoredRawPath,
    string? Error = null);

/// <summary>
/// Analyzes User/Machine <c>PATH</c> variables read-only and manages strict atomic JSON backups
/// and explicit rollback operations.
/// </summary>
public interface IEnvPathManager
{
    EnvPathDiagnostics Analyze(EnvPathScope scope);

    EnvPathBackupResult CreateBackup(EnvPathScope scope, string backupPath, string? note = null);

    bool TryLoadBackups(string backupPath, out IReadOnlyList<EnvPathBackupRecord> records, out string? error);

    EnvPathRollbackResult Rollback(string backupPath, string backupId);
}
