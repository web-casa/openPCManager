using System.Security.Cryptography;
using System.Text;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Tools;

public sealed record UserEnvPathChangeRequest(
    string? NewRawPath,
    string? RestoreBackupId,
    string? Note = null,
    string? ExpectedOriginalRawHash = null);

public sealed record UserEnvPathChangeResult(
    bool Succeeded,
    string? AppliedRawPath,
    string? BackupId,
    bool IsRestore,
    string? Error = null);

/// <summary>
/// Coordinates approved current-user <c>PATH</c> edits and rollbacks with strict control-character
/// validation, backup-before-write in <c>%LOCALAPPDATA%\openPCManager\envpath-backups\user-path-backups.json</c>,
/// read-back verification, and optional <see cref="OperationJournal"/> logging.
/// </summary>
public sealed class UserEnvPathEngine
{
    public const int MaxPathChars = HelperRequest.MaxEnvPathChars;
    public const int MaxNoteChars = 256;

    public static string DefaultBackupPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager",
        "envpath-backups",
        "user-path-backups.json");

    private readonly IEnvPathManager _envPathManager;
    private readonly Action<string> _writeUserPath;
    private readonly Func<string> _readUserPath;
    private readonly string _backupPath;
    private readonly TimeProvider _clock;
    private readonly OperationJournal? _journal;

    public UserEnvPathEngine(
        IEnvPathManager envPathManager,
        Action<string> writeUserPath,
        Func<string>? readUserPath = null,
        string? backupPath = null,
        TimeProvider? clock = null,
        OperationJournal? journal = null)
    {
        ArgumentNullException.ThrowIfNull(envPathManager);
        ArgumentNullException.ThrowIfNull(writeUserPath);
        _envPathManager = envPathManager;
        _writeUserPath = writeUserPath;
        _readUserPath = readUserPath ?? (() => envPathManager.Analyze(EnvPathScope.User).RawPath);
        _backupPath = string.IsNullOrWhiteSpace(backupPath) ? DefaultBackupPath : backupPath;
        _clock = clock ?? TimeProvider.System;
        _journal = journal;
    }

    public string BackupPath => _backupPath;

    public static string ComputeRawHash(string? rawPath) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawPath ?? string.Empty)));

    public static bool IsValidRequest(UserEnvPathChangeRequest? request)
    {
        if (request is null)
        {
            return false;
        }

        if (request.Note is not null && (request.Note.Length > MaxNoteChars || request.Note.Any(static ch => ch < 0x20)))
        {
            return false;
        }

        if (request.ExpectedOriginalRawHash is not null && !IsHex64(request.ExpectedOriginalRawHash))
        {
            return false;
        }

        var hasNewPath = request.NewRawPath is not null;
        var hasRestoreId = request.RestoreBackupId is not null;
        if (hasNewPath == hasRestoreId)
        {
            return false;
        }

        if (hasNewPath)
        {
            return HelperRequest.IsValidEnvPathValue(request.NewRawPath);
        }

        return HelperRequest.IsSafeBackupId(request.RestoreBackupId);
    }

    public UserEnvPathChangeResult Execute(ApprovedUserEnvPathChange approval)
    {
        var startedAt = ValidateAndConsume(approval);
        var request = approval.Request;
        return request.NewRawPath is not null
            ? ApplyNewPath(request.NewRawPath, request.Note, request.ExpectedOriginalRawHash, startedAt)
            : RestoreBackup(request.RestoreBackupId!, startedAt);
    }

    private static bool IsHex64(string value) =>
        value.Length == 64 && value.AsSpan().IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    private UserEnvPathChangeResult ApplyNewPath(string newRawPath, string? note, string? expectedOriginalHash, DateTimeOffset startedAt)
    {
        const string ruleId = "envpath.user.apply";
        using var writer = TryBeginJournal(startedAt, ruleId);
        writer?.RecordIntent(1, ruleId, "HKCU\\Environment\\Path", CleanAction.Delete, newRawPath.Length);

        if (!HelperRequest.IsValidEnvPathValue(newRawPath))
        {
            const string err = "PATH value exceeds length limit or contains illegal control characters.";
            RecordJournalResult(writer, ruleId, "HKCU\\Environment\\Path", CleanOutcome.Failed, CleanReason.ScopeBlocked);
            return new(false, null, null, IsRestore: false, Error: err);
        }

        if (expectedOriginalHash is not null)
        {
            var currentRaw = _readUserPath() ?? string.Empty;
            if (!string.Equals(ComputeRawHash(currentRaw), expectedOriginalHash, StringComparison.OrdinalIgnoreCase))
            {
                const string err = "User PATH changed since approval; refresh and retry.";
                RecordJournalResult(writer, ruleId, "HKCU\\Environment\\Path", CleanOutcome.Failed, CleanReason.Changed);
                return new(false, currentRaw, null, IsRestore: false, Error: err);
            }
        }

        var backup = _envPathManager.CreateBackup(
            EnvPathScope.User,
            _backupPath,
            note ?? "Before UserEnvPathEngine apply");
        if (!backup.Succeeded || backup.Record is null)
        {
            var err = $"Failed to create PATH backup before writing: {backup.Error}";
            RecordJournalResult(writer, ruleId, "HKCU\\Environment\\Path", CleanOutcome.Failed, CleanReason.QuarantineFailed);
            return new(false, null, null, IsRestore: false, Error: err);
        }

        try
        {
            _writeUserPath(newRawPath);
            var readBack = _readUserPath() ?? string.Empty;
            if (!string.Equals(readBack, newRawPath, StringComparison.Ordinal))
            {
                const string err = "User PATH read-back did not match the requested value.";
                RecordJournalResult(writer, ruleId, "HKCU\\Environment\\Path", CleanOutcome.Failed, CleanReason.Changed);
                return new(false, readBack, backup.Record.BackupId, IsRestore: false, Error: err);
            }

            RecordJournalResult(writer, ruleId, "HKCU\\Environment\\Path", CleanOutcome.Deleted, CleanReason.None);
            return new(true, readBack, backup.Record.BackupId, IsRestore: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            RecordJournalResult(writer, ruleId, "HKCU\\Environment\\Path", CleanOutcome.Failed, CleanReason.AccessDenied);
            return new(false, null, backup.Record.BackupId, IsRestore: false, Error: ex.Message);
        }
    }

    private UserEnvPathChangeResult RestoreBackup(string backupId, DateTimeOffset startedAt)
    {
        const string ruleId = "envpath.user.restore";
        using var writer = TryBeginJournal(startedAt, ruleId);
        writer?.RecordIntent(1, ruleId, $"HKCU\\Environment\\Path#{backupId}", CleanAction.Delete, 0);

        if (!HelperRequest.IsSafeBackupId(backupId))
        {
            RecordJournalResult(writer, ruleId, backupId, CleanOutcome.Failed, CleanReason.ScopeBlocked);
            return new(false, null, backupId, IsRestore: true, Error: "Invalid backup identifier.");
        }

        if (!_envPathManager.TryLoadBackups(_backupPath, out var records, out var loadError))
        {
            RecordJournalResult(writer, ruleId, backupId, CleanOutcome.Failed, CleanReason.Unreadable);
            return new(false, null, backupId, IsRestore: true, Error: $"Cannot load backup store: {loadError}");
        }

        var match = records.FirstOrDefault(r => string.Equals(r.BackupId, backupId, StringComparison.Ordinal));
        if (match is null)
        {
            RecordJournalResult(writer, ruleId, backupId, CleanOutcome.Failed, CleanReason.Vanished);
            return new(false, null, backupId, IsRestore: true, Error: $"Backup ID '{backupId}' was not found.");
        }

        if (match.Scope != EnvPathScope.User)
        {
            RecordJournalResult(writer, ruleId, backupId, CleanOutcome.Failed, CleanReason.ScopeBlocked);
            return new(false, null, backupId, IsRestore: true, Error: "Backup record does not belong to current-user PATH scope.");
        }

        if (!HelperRequest.IsValidEnvPathValue(match.OriginalRawPath))
        {
            RecordJournalResult(writer, ruleId, backupId, CleanOutcome.Failed, CleanReason.ScopeBlocked);
            return new(false, null, backupId, IsRestore: true, Error: "Backup PATH value contains illegal control characters or exceeds maximum length.");
        }

        var rollback = _envPathManager.Rollback(_backupPath, backupId);
        if (!rollback.Succeeded)
        {
            RecordJournalResult(writer, ruleId, backupId, CleanOutcome.Failed, CleanReason.Unreadable);
            return new(false, null, backupId, IsRestore: true, Error: rollback.Error);
        }

        var readBack = _readUserPath() ?? string.Empty;
        if (!string.Equals(readBack, rollback.RestoredRawPath, StringComparison.Ordinal))
        {
            RecordJournalResult(writer, ruleId, backupId, CleanOutcome.Failed, CleanReason.Changed);
            return new(false, readBack, backupId, IsRestore: true, Error: "User PATH restore read-back mismatch.");
        }

        RecordJournalResult(writer, ruleId, backupId, CleanOutcome.Deleted, CleanReason.None);
        return new(true, readBack, backupId, IsRestore: true);
    }

    private OperationJournalWriter? TryBeginJournal(DateTimeOffset startedAt, string ruleId)
    {
        if (_journal is null)
        {
            return null;
        }

        try
        {
            return _journal.Begin(Guid.NewGuid(), Guid.NewGuid(), ruleId, startedAt, 1, [ruleId], null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private void RecordJournalResult(
        OperationJournalWriter? writer,
        string ruleId,
        string target,
        CleanOutcome outcome,
        CleanReason reason)
    {
        writer?.RecordResult(1, new FileCleanResult(ruleId, target, CleanAction.Delete, outcome, reason, 0, 0));
        writer?.RecordFinish(_clock.GetUtcNow(), cancelled: false, 0, 0, null);
    }

    private DateTimeOffset ValidateAndConsume(ApprovedUserEnvPathChange approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var now = _clock.GetUtcNow();
        if (approval.IsConsumed || now > approval.ExpiresAt || !IsValidRequest(approval.Request))
        {
            throw new InvalidOperationException("The user PATH change approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashUserEnvPathChange(approval.Request);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.RequestHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The user PATH change approval is no longer valid.");
        }

        return now;
    }
}
