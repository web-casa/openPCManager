using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPCManager.Core.Security;

namespace OpenPCManager.Windows;

internal readonly record struct PolicyExecResult(
    bool Success,
    DefenderPolicyChangeStatus FailureStatus,
    string? ErrorMessage = null);

internal readonly record struct PolicyReadResult<T>(
    bool Success,
    DefenderPolicyChangeStatus FailureStatus,
    T? Value,
    string? ErrorMessage = null);

internal interface IDefenderPolicyExecutor
{
    Task<PolicyReadResult<(bool Configured, AsrRuleMode Mode)>> ReadAsrRuleAsync(string normalizedGuid, CancellationToken cancel);
    Task<PolicyExecResult> SetAsrRuleAsync(string normalizedGuid, AsrRuleMode mode, CancellationToken cancel);
    Task<PolicyExecResult> RemoveAsrRuleAsync(string normalizedGuid, CancellationToken cancel);

    Task<PolicyReadResult<CfaMode>> ReadCfaModeAsync(CancellationToken cancel);
    Task<PolicyExecResult> SetCfaModeAsync(CfaMode mode, CancellationToken cancel);

    Task<PolicyReadResult<IReadOnlyList<string>>> ReadCfaProtectedFoldersAsync(CancellationToken cancel);
    Task<PolicyExecResult> AddCfaProtectedFolderAsync(string folderPath, CancellationToken cancel);
    Task<PolicyExecResult> RemoveCfaProtectedFolderAsync(string folderPath, CancellationToken cancel);

    Task<PolicyReadResult<IReadOnlyList<string>>> ReadCfaAllowedAppsAsync(CancellationToken cancel);
    Task<PolicyExecResult> AddCfaAllowedAppAsync(string executablePath, CancellationToken cancel);
    Task<PolicyExecResult> RemoveCfaAllowedAppAsync(string executablePath, CancellationToken cancel);

    Task<PolicyReadResult<IReadOnlyList<string>>> ReadExclusionsAsync(DefenderExclusionKind kind, CancellationToken cancel);
    Task<PolicyExecResult> AddExclusionAsync(DefenderExclusionKind kind, string value, CancellationToken cancel);
    Task<PolicyExecResult> RemoveExclusionAsync(DefenderExclusionKind kind, string value, CancellationToken cancel);
}

/// <summary>
/// Applies Microsoft Defender policy changes (ASR rules, Controlled Folder Access, exclusions)
/// with atomic JSON backup-before-write, strict input validation, read-back verification,
/// explicit error statuses, and backup-based rollback.
/// </summary>
public sealed class DefenderPolicyManager : IDefenderPolicyWriter
{
    public const string CurrentSchemaVersion = "1";

    internal const string KindAsrRule = "asr_rule";
    internal const string KindCfaMode = "cfa_mode";
    internal const string KindCfaProtectedFolder = "cfa_protected_folder";
    internal const string KindCfaAllowedApp = "cfa_allowed_app";
    internal const string KindExclusionPath = "exclusion_path";
    internal const string KindExclusionExtension = "exclusion_extension";
    internal const string KindExclusionProcess = "exclusion_process";
    internal const string KindExclusionIp = "exclusion_ip";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _backupDirectory;
    private readonly IDefenderPolicyExecutor _executor;
    private readonly TimeProvider _clock;

    public DefenderPolicyManager(string? backupDirectory = null, TimeProvider? clock = null)
        : this(
            string.IsNullOrWhiteSpace(backupDirectory)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "openPCManager",
                    "DefenderBackups")
                : backupDirectory,
            new PowerShellDefenderPolicyExecutor(),
            clock)
    {
    }

    internal DefenderPolicyManager(string backupDirectory, IDefenderPolicyExecutor executor, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupDirectory);
        ArgumentNullException.ThrowIfNull(executor);
        _backupDirectory = backupDirectory;
        _executor = executor;
        _clock = clock ?? TimeProvider.System;
    }

    public string BackupDirectory => _backupDirectory;

    public async Task<DefenderPolicyChangeResult> SetAsrRuleModeAsync(
        string ruleGuid,
        AsrRuleMode mode,
        CancellationToken cancel = default)
    {
        if (!AsrCatalog.TryNormalizeGuid(ruleGuid, out var normalizedGuid))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, ruleGuid ?? string.Empty, ErrorMessage: "Invalid ASR rule GUID format.");
        }

        if (!AsrCatalog.IsValidActionMode(mode))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, normalizedGuid, ErrorMessage: "Invalid ASR rule mode.");
        }

        var current = await _executor.ReadAsrRuleAsync(normalizedGuid, cancel).ConfigureAwait(false);
        if (!current.Success)
        {
            return new(current.FailureStatus, normalizedGuid, ErrorMessage: current.ErrorMessage);
        }

        var (hadPrior, priorMode) = current.Value;
        if (hadPrior && priorMode == mode)
        {
            return new(DefenderPolicyChangeStatus.AlreadyInState, normalizedGuid, mode.ToString(), priorMode.ToString());
        }

        if (!TryWriteBackupAtomic(
                KindAsrRule,
                normalizedGuid,
                hadPrior,
                hadPrior ? priorMode.ToString() : null,
                out var backupPath,
                out var backupError))
        {
            return new(DefenderPolicyChangeStatus.BackupFailed, normalizedGuid, mode.ToString(), ErrorMessage: backupError);
        }

        var exec = await _executor.SetAsrRuleAsync(normalizedGuid, mode, cancel).ConfigureAwait(false);
        if (!exec.Success)
        {
            return new(exec.FailureStatus, normalizedGuid, mode.ToString(), BackupPath: backupPath, ErrorMessage: exec.ErrorMessage);
        }

        var verify = await _executor.ReadAsrRuleAsync(normalizedGuid, cancel).ConfigureAwait(false);
        if (!verify.Success)
        {
            return new(DefenderPolicyChangeStatus.VerifyFailed, normalizedGuid, mode.ToString(), BackupPath: backupPath, ErrorMessage: verify.ErrorMessage);
        }

        var (afterConfigured, afterMode) = verify.Value;
        if (!afterConfigured || afterMode != mode)
        {
            return new(
                DefenderPolicyChangeStatus.VerifyFailed,
                normalizedGuid,
                ExpectedValue: mode.ToString(),
                ObservedValue: afterConfigured ? afterMode.ToString() : "NotConfigured",
                BackupPath: backupPath,
                ErrorMessage: "Read-back ASR rule mode did not match the requested mode.");
        }

        return new(DefenderPolicyChangeStatus.Applied, normalizedGuid, mode.ToString(), afterMode.ToString(), backupPath);
    }

    public async Task<DefenderPolicyChangeResult> SetCfaModeAsync(CfaMode mode, CancellationToken cancel = default)
    {
        const string targetId = "defender.cfa";
        if (!CfaPolicy.IsValidMode(mode))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, targetId, ErrorMessage: "Invalid CFA mode.");
        }

        var current = await _executor.ReadCfaModeAsync(cancel).ConfigureAwait(false);
        if (!current.Success)
        {
            return new(current.FailureStatus, targetId, ErrorMessage: current.ErrorMessage);
        }

        var priorMode = current.Value;
        if (priorMode == mode)
        {
            return new(DefenderPolicyChangeStatus.AlreadyInState, targetId, mode.ToString(), priorMode.ToString());
        }

        var hadPrior = priorMode != CfaMode.Unknown;
        if (!TryWriteBackupAtomic(
                KindCfaMode,
                targetId,
                hadPrior,
                hadPrior ? priorMode.ToString() : null,
                out var backupPath,
                out var backupError))
        {
            return new(DefenderPolicyChangeStatus.BackupFailed, targetId, mode.ToString(), ErrorMessage: backupError);
        }

        var exec = await _executor.SetCfaModeAsync(mode, cancel).ConfigureAwait(false);
        if (!exec.Success)
        {
            return new(exec.FailureStatus, targetId, mode.ToString(), BackupPath: backupPath, ErrorMessage: exec.ErrorMessage);
        }

        var verify = await _executor.ReadCfaModeAsync(cancel).ConfigureAwait(false);
        if (!verify.Success || verify.Value != mode)
        {
            return new(
                DefenderPolicyChangeStatus.VerifyFailed,
                targetId,
                ExpectedValue: mode.ToString(),
                ObservedValue: verify.Success ? verify.Value.ToString() : null,
                BackupPath: backupPath,
                ErrorMessage: verify.Success ? "Read-back CFA mode did not match the requested mode." : verify.ErrorMessage);
        }

        return new(DefenderPolicyChangeStatus.Applied, targetId, mode.ToString(), verify.Value.ToString(), backupPath);
    }

    public async Task<DefenderPolicyChangeResult> AddCfaProtectedFolderAsync(string folderPath, CancellationToken cancel = default)
    {
        var (valid, normalized, errorKey) = CfaPolicy.ValidateProtectedFolder(folderPath);
        if (!valid)
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, folderPath ?? string.Empty, ErrorMessage: errorKey);
        }

        return await ChangeListItemAsync(
            KindCfaProtectedFolder,
            normalized,
            add: true,
            _executor.ReadCfaProtectedFoldersAsync,
            _executor.AddCfaProtectedFolderAsync,
            _executor.RemoveCfaProtectedFolderAsync,
            cancel).ConfigureAwait(false);
    }

    public async Task<DefenderPolicyChangeResult> RemoveCfaProtectedFolderAsync(string folderPath, CancellationToken cancel = default)
    {
        if (!TryValidateBasicValue(folderPath, out var normalized, out var error))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, folderPath ?? string.Empty, ErrorMessage: error);
        }

        return await ChangeListItemAsync(
            KindCfaProtectedFolder,
            normalized,
            add: false,
            _executor.ReadCfaProtectedFoldersAsync,
            _executor.AddCfaProtectedFolderAsync,
            _executor.RemoveCfaProtectedFolderAsync,
            cancel).ConfigureAwait(false);
    }

    public async Task<DefenderPolicyChangeResult> AddCfaAllowedAppAsync(string executablePath, CancellationToken cancel = default)
    {
        var (valid, normalized, _, errorOrWarn) = CfaPolicy.ValidateAllowedApp(executablePath);
        if (!valid)
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, executablePath ?? string.Empty, ErrorMessage: errorOrWarn);
        }

        return await ChangeListItemAsync(
            KindCfaAllowedApp,
            normalized,
            add: true,
            _executor.ReadCfaAllowedAppsAsync,
            _executor.AddCfaAllowedAppAsync,
            _executor.RemoveCfaAllowedAppAsync,
            cancel).ConfigureAwait(false);
    }

    public async Task<DefenderPolicyChangeResult> RemoveCfaAllowedAppAsync(string executablePath, CancellationToken cancel = default)
    {
        if (!TryValidateBasicValue(executablePath, out var normalized, out var error))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, executablePath ?? string.Empty, ErrorMessage: error);
        }

        return await ChangeListItemAsync(
            KindCfaAllowedApp,
            normalized,
            add: false,
            _executor.ReadCfaAllowedAppsAsync,
            _executor.AddCfaAllowedAppAsync,
            _executor.RemoveCfaAllowedAppAsync,
            cancel).ConfigureAwait(false);
    }

    public async Task<DefenderPolicyChangeResult> RemoveExclusionAsync(
        DefenderExclusionKind kind,
        string value,
        CancellationToken cancel = default)
    {
        if (!Enum.IsDefined(kind))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, value ?? string.Empty, ErrorMessage: "Unknown exclusion kind.");
        }

        if (!TryValidateBasicValue(value, out var cleaned, out var error))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, value ?? string.Empty, ErrorMessage: error);
        }

        var policyKind = ExclusionKindToPolicyKind(kind);
        return await ChangeListItemAsync(
            policyKind,
            cleaned,
            add: false,
            ct => _executor.ReadExclusionsAsync(kind, ct),
            (v, ct) => _executor.AddExclusionAsync(kind, v, ct),
            (v, ct) => _executor.RemoveExclusionAsync(kind, v, ct),
            cancel).ConfigureAwait(false);
    }

    public async Task<DefenderPolicyChangeResult> RollbackFromBackupAsync(string backupPath, CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, backupPath ?? string.Empty, ErrorMessage: "Backup file not found.");
        }

        // Constrain rollback strictly to the configured backup directory.
        var fullDir = Path.GetFullPath(_backupDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var fullBackup = Path.GetFullPath(backupPath);
        if (!fullBackup.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, backupPath, ErrorMessage: "Backup path must reside inside the configured backup directory.");
        }

        DefenderPolicyBackupRecord? record;
        try
        {
            var bytes = await File.ReadAllBytesAsync(backupPath, cancel).ConfigureAwait(false);
            record = JsonSerializer.Deserialize<DefenderPolicyBackupRecord>(bytes, JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(DefenderPolicyChangeStatus.Failed, backupPath, ErrorMessage: $"Failed to read backup file: {ex.Message}");
        }

        if (record is null || !string.Equals(record.SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, backupPath, ErrorMessage: "Backup file schema is missing or unsupported.");
        }

        return record.PolicyKind switch
        {
            KindAsrRule => await RollbackAsrRuleAsync(record, backupPath, cancel).ConfigureAwait(false),
            KindCfaMode => await RollbackCfaModeAsync(record, backupPath, cancel).ConfigureAwait(false),
            KindCfaProtectedFolder => await RollbackListItemAsync(
                record,
                backupPath,
                _executor.ReadCfaProtectedFoldersAsync,
                _executor.AddCfaProtectedFolderAsync,
                _executor.RemoveCfaProtectedFolderAsync,
                cancel).ConfigureAwait(false),
            KindCfaAllowedApp => await RollbackListItemAsync(
                record,
                backupPath,
                _executor.ReadCfaAllowedAppsAsync,
                _executor.AddCfaAllowedAppAsync,
                _executor.RemoveCfaAllowedAppAsync,
                cancel).ConfigureAwait(false),
            KindExclusionPath => await RollbackExclusionAsync(DefenderExclusionKind.Path, record, backupPath, cancel).ConfigureAwait(false),
            KindExclusionExtension => await RollbackExclusionAsync(DefenderExclusionKind.Extension, record, backupPath, cancel).ConfigureAwait(false),
            KindExclusionProcess => await RollbackExclusionAsync(DefenderExclusionKind.Process, record, backupPath, cancel).ConfigureAwait(false),
            KindExclusionIp => await RollbackExclusionAsync(DefenderExclusionKind.IpAddress, record, backupPath, cancel).ConfigureAwait(false),
            _ => new(DefenderPolicyChangeStatus.InvalidInput, record.TargetId, BackupPath: backupPath, ErrorMessage: $"Unsupported backup policy kind: {record.PolicyKind}"),
        };
    }

    private async Task<DefenderPolicyChangeResult> ChangeListItemAsync(
        string policyKind,
        string value,
        bool add,
        Func<CancellationToken, Task<PolicyReadResult<IReadOnlyList<string>>>> readFunc,
        Func<string, CancellationToken, Task<PolicyExecResult>> addFunc,
        Func<string, CancellationToken, Task<PolicyExecResult>> removeFunc,
        CancellationToken cancel)
    {
        var current = await readFunc(cancel).ConfigureAwait(false);
        if (!current.Success)
        {
            return new(current.FailureStatus, value, ErrorMessage: current.ErrorMessage);
        }

        var exists = ContainsIgnoreCase(current.Value, value);
        if (add && exists)
        {
            return new(DefenderPolicyChangeStatus.AlreadyInState, value, "Present", "Present");
        }

        if (!add && !exists)
        {
            return new(DefenderPolicyChangeStatus.AlreadyInState, value, "Absent", "Absent");
        }

        if (!TryWriteBackupAtomic(
                policyKind,
                value,
                hadPriorValue: exists,
                priorValue: exists ? "Present" : "Absent",
                out var backupPath,
                out var backupError))
        {
            return new(DefenderPolicyChangeStatus.BackupFailed, value, add ? "Present" : "Absent", ErrorMessage: backupError);
        }

        var exec = add
            ? await addFunc(value, cancel).ConfigureAwait(false)
            : await removeFunc(value, cancel).ConfigureAwait(false);
        if (!exec.Success)
        {
            return new(exec.FailureStatus, value, add ? "Present" : "Absent", BackupPath: backupPath, ErrorMessage: exec.ErrorMessage);
        }

        var verify = await readFunc(cancel).ConfigureAwait(false);
        if (!verify.Success)
        {
            return new(DefenderPolicyChangeStatus.VerifyFailed, value, add ? "Present" : "Absent", BackupPath: backupPath, ErrorMessage: verify.ErrorMessage);
        }

        var afterExists = ContainsIgnoreCase(verify.Value, value);
        if (afterExists != add)
        {
            return new(
                DefenderPolicyChangeStatus.VerifyFailed,
                value,
                ExpectedValue: add ? "Present" : "Absent",
                ObservedValue: afterExists ? "Present" : "Absent",
                BackupPath: backupPath,
                ErrorMessage: "Read-back list state did not match the requested change.");
        }

        return new(DefenderPolicyChangeStatus.Applied, value, add ? "Present" : "Absent", afterExists ? "Present" : "Absent", backupPath);
    }

    private async Task<DefenderPolicyChangeResult> RollbackAsrRuleAsync(
        DefenderPolicyBackupRecord record,
        string backupPath,
        CancellationToken cancel)
    {
        if (!AsrCatalog.TryNormalizeGuid(record.TargetId, out var normalizedGuid))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, record.TargetId, BackupPath: backupPath, ErrorMessage: "Invalid ASR GUID in backup.");
        }

        if (!record.HadPriorValue)
        {
            var remove = await _executor.RemoveAsrRuleAsync(normalizedGuid, cancel).ConfigureAwait(false);
            if (!remove.Success)
            {
                return new(remove.FailureStatus, normalizedGuid, "NotConfigured", BackupPath: backupPath, ErrorMessage: remove.ErrorMessage);
            }

            var verify = await _executor.ReadAsrRuleAsync(normalizedGuid, cancel).ConfigureAwait(false);
            if (!verify.Success || verify.Value.Configured)
            {
                return new(
                    DefenderPolicyChangeStatus.VerifyFailed,
                    normalizedGuid,
                    ExpectedValue: "NotConfigured",
                    ObservedValue: verify.Success ? verify.Value.Mode.ToString() : null,
                    BackupPath: backupPath,
                    ErrorMessage: verify.Success ? "ASR rule remained configured after rollback." : verify.ErrorMessage);
            }

            return new(DefenderPolicyChangeStatus.Restored, normalizedGuid, "NotConfigured", "NotConfigured", backupPath);
        }

        if (!Enum.TryParse<AsrRuleMode>(record.PriorValue, ignoreCase: true, out var priorMode)
            || !AsrCatalog.IsValidActionMode(priorMode))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, normalizedGuid, BackupPath: backupPath, ErrorMessage: "Invalid prior ASR mode in backup.");
        }

        var exec = await _executor.SetAsrRuleAsync(normalizedGuid, priorMode, cancel).ConfigureAwait(false);
        if (!exec.Success)
        {
            return new(exec.FailureStatus, normalizedGuid, priorMode.ToString(), BackupPath: backupPath, ErrorMessage: exec.ErrorMessage);
        }

        var readBack = await _executor.ReadAsrRuleAsync(normalizedGuid, cancel).ConfigureAwait(false);
        if (!readBack.Success || !readBack.Value.Configured || readBack.Value.Mode != priorMode)
        {
            return new(
                DefenderPolicyChangeStatus.VerifyFailed,
                normalizedGuid,
                ExpectedValue: priorMode.ToString(),
                ObservedValue: readBack.Success && readBack.Value.Configured ? readBack.Value.Mode.ToString() : "NotConfigured",
                BackupPath: backupPath,
                ErrorMessage: readBack.Success ? "Read-back ASR rule mode did not match backup value." : readBack.ErrorMessage);
        }

        return new(DefenderPolicyChangeStatus.Restored, normalizedGuid, priorMode.ToString(), readBack.Value.Mode.ToString(), backupPath);
    }

    private async Task<DefenderPolicyChangeResult> RollbackCfaModeAsync(
        DefenderPolicyBackupRecord record,
        string backupPath,
        CancellationToken cancel)
    {
        if (!record.HadPriorValue
            || !Enum.TryParse<CfaMode>(record.PriorValue, ignoreCase: true, out var priorMode)
            || !CfaPolicy.IsValidMode(priorMode))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, record.TargetId, BackupPath: backupPath, ErrorMessage: "Invalid prior CFA mode in backup.");
        }

        var exec = await _executor.SetCfaModeAsync(priorMode, cancel).ConfigureAwait(false);
        if (!exec.Success)
        {
            return new(exec.FailureStatus, record.TargetId, priorMode.ToString(), BackupPath: backupPath, ErrorMessage: exec.ErrorMessage);
        }

        var readBack = await _executor.ReadCfaModeAsync(cancel).ConfigureAwait(false);
        if (!readBack.Success || readBack.Value != priorMode)
        {
            return new(
                DefenderPolicyChangeStatus.VerifyFailed,
                record.TargetId,
                ExpectedValue: priorMode.ToString(),
                ObservedValue: readBack.Success ? readBack.Value.ToString() : null,
                BackupPath: backupPath,
                ErrorMessage: readBack.Success ? "Read-back CFA mode did not match backup value." : readBack.ErrorMessage);
        }

        return new(DefenderPolicyChangeStatus.Restored, record.TargetId, priorMode.ToString(), readBack.Value.ToString(), backupPath);
    }

    private Task<DefenderPolicyChangeResult> RollbackExclusionAsync(
        DefenderExclusionKind kind,
        DefenderPolicyBackupRecord record,
        string backupPath,
        CancellationToken cancel) =>
        RollbackListItemAsync(
            record,
            backupPath,
            ct => _executor.ReadExclusionsAsync(kind, ct),
            (v, ct) => _executor.AddExclusionAsync(kind, v, ct),
            (v, ct) => _executor.RemoveExclusionAsync(kind, v, ct),
            cancel);

    private static async Task<DefenderPolicyChangeResult> RollbackListItemAsync(
        DefenderPolicyBackupRecord record,
        string backupPath,
        Func<CancellationToken, Task<PolicyReadResult<IReadOnlyList<string>>>> readFunc,
        Func<string, CancellationToken, Task<PolicyExecResult>> addFunc,
        Func<string, CancellationToken, Task<PolicyExecResult>> removeFunc,
        CancellationToken cancel)
    {
        if (!TryValidateBasicValue(record.TargetId, out var cleaned, out var err))
        {
            return new(DefenderPolicyChangeStatus.InvalidInput, record.TargetId, BackupPath: backupPath, ErrorMessage: err);
        }

        var shouldBePresent = record.HadPriorValue;
        var exec = shouldBePresent
            ? await addFunc(cleaned, cancel).ConfigureAwait(false)
            : await removeFunc(cleaned, cancel).ConfigureAwait(false);
        if (!exec.Success)
        {
            return new(exec.FailureStatus, cleaned, shouldBePresent ? "Present" : "Absent", BackupPath: backupPath, ErrorMessage: exec.ErrorMessage);
        }

        var verify = await readFunc(cancel).ConfigureAwait(false);
        if (!verify.Success)
        {
            return new(DefenderPolicyChangeStatus.VerifyFailed, cleaned, shouldBePresent ? "Present" : "Absent", BackupPath: backupPath, ErrorMessage: verify.ErrorMessage);
        }

        var afterPresent = ContainsIgnoreCase(verify.Value, cleaned);
        if (afterPresent != shouldBePresent)
        {
            return new(
                DefenderPolicyChangeStatus.VerifyFailed,
                cleaned,
                ExpectedValue: shouldBePresent ? "Present" : "Absent",
                ObservedValue: afterPresent ? "Present" : "Absent",
                BackupPath: backupPath,
                ErrorMessage: "Read-back list state did not match backup value.");
        }

        return new(DefenderPolicyChangeStatus.Restored, cleaned, shouldBePresent ? "Present" : "Absent", afterPresent ? "Present" : "Absent", backupPath);
    }

    private bool TryWriteBackupAtomic(
        string policyKind,
        string targetId,
        bool hadPriorValue,
        string? priorValue,
        out string? backupPath,
        out string? errorMessage)
    {
        backupPath = null;
        errorMessage = null;
        string? tempPath = null;

        try
        {
            Directory.CreateDirectory(_backupDirectory);
            var now = _clock.GetUtcNow();
            var record = new DefenderPolicyBackupRecord(
                CurrentSchemaVersion,
                policyKind,
                targetId,
                hadPriorValue,
                priorValue,
                now);

            var stamp = now.ToString("yyyyMMddTHHmmssfffZ", System.Globalization.CultureInfo.InvariantCulture);
            var nonce = Guid.NewGuid().ToString("N")[..8];
            var fileName = $"{policyKind}-{stamp}-{nonce}.json";
            var finalPath = Path.Combine(_backupDirectory, fileName);
            tempPath = Path.Combine(_backupDirectory, $".tmp-{Guid.NewGuid():N}");

            var bytes = JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions);
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, finalPath, overwrite: true);
            tempPath = null;
            backupPath = finalPath;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (tempPath is not null)
            {
                try { File.Delete(tempPath); }
                catch (Exception) { }
            }

            errorMessage = ex.Message;
            return false;
        }
    }

    private static string ExclusionKindToPolicyKind(DefenderExclusionKind kind) => kind switch
    {
        DefenderExclusionKind.Path => KindExclusionPath,
        DefenderExclusionKind.Extension => KindExclusionExtension,
        DefenderExclusionKind.Process => KindExclusionProcess,
        DefenderExclusionKind.IpAddress => KindExclusionIp,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static bool TryValidateBasicValue(string? raw, out string cleaned, out string? error)
    {
        cleaned = string.Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(raw) || raw.Any(char.IsControl) || raw.Length > 1024)
        {
            error = "Value must be non-empty, free of control characters, and at most 1024 characters.";
            return false;
        }

        cleaned = raw.Trim();
        return true;
    }

    private static bool ContainsIgnoreCase(IReadOnlyList<string>? items, string value) =>
        items is not null && items.Any(item => string.Equals(item?.Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Production executor using constant PowerShell command literals with environment-variable
    /// parameter passing so untrusted values are never interpolated into command strings.
    /// </summary>
    private sealed class PowerShellDefenderPolicyExecutor : IDefenderPolicyExecutor
    {
        private static string PowerShellExe =>
            Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

        public async Task<PolicyReadResult<(bool Configured, AsrRuleMode Mode)>> ReadAsrRuleAsync(
            string normalizedGuid,
            CancellationToken cancel)
        {
            const string script =
                "$ErrorActionPreference='Stop'; " +
                "$p=Get-MpPreference; " +
                "$ids=@($p.AttackSurfaceReductionRules_Ids); " +
                "$acts=@($p.AttackSurfaceReductionRules_Actions); " +
                "for($i=0; $i -lt [Math]::Min($ids.Count,$acts.Count); $i++){ " +
                "if($ids[$i] -ieq $env:OPCM_RULE_ID){ Write-Output ('FOUND:' + [int]$acts[$i]); exit 0 } }; " +
                "Write-Output 'MISSING'";

            var res = await RunAsync(script, new Dictionary<string, string> { ["OPCM_RULE_ID"] = normalizedGuid }, cancel)
                .ConfigureAwait(false);
            if (!res.Success)
            {
                return new(false, res.FailureStatus, default, res.ErrorMessage);
            }

            var line = res.StdOut.Trim();
            if (line.Equals("MISSING", StringComparison.Ordinal))
            {
                return new(true, DefenderPolicyChangeStatus.Applied, (false, AsrRuleMode.Disabled));
            }

            if (line.StartsWith("FOUND:", StringComparison.Ordinal)
                && int.TryParse(line["FOUND:".Length..], System.Globalization.CultureInfo.InvariantCulture, out var rawAction))
            {
                return new(true, DefenderPolicyChangeStatus.Applied, (true, AsrCatalog.ParseMode(rawAction)));
            }

            return new(false, DefenderPolicyChangeStatus.Failed, default, $"Unexpected ASR read output: {line}");
        }

        public async Task<PolicyExecResult> SetAsrRuleAsync(string normalizedGuid, AsrRuleMode mode, CancellationToken cancel)
        {
            const string script =
                "$ErrorActionPreference='Stop'; " +
                "Add-MpPreference -AttackSurfaceReductionRules_Ids $env:OPCM_RULE_ID -AttackSurfaceReductionRules_Actions ([int]$env:OPCM_ACTION)";

            var res = await RunAsync(
                script,
                new Dictionary<string, string>
                {
                    ["OPCM_RULE_ID"] = normalizedGuid,
                    ["OPCM_ACTION"] = AsrCatalog.ToRawAction(mode).ToString(System.Globalization.CultureInfo.InvariantCulture),
                },
                cancel).ConfigureAwait(false);
            return ToExecResult(res);
        }

        public async Task<PolicyExecResult> RemoveAsrRuleAsync(string normalizedGuid, CancellationToken cancel)
        {
            const string script =
                "$ErrorActionPreference='Stop'; " +
                "Remove-MpPreference -AttackSurfaceReductionRules_Ids $env:OPCM_RULE_ID";

            var res = await RunAsync(script, new Dictionary<string, string> { ["OPCM_RULE_ID"] = normalizedGuid }, cancel)
                .ConfigureAwait(false);
            return ToExecResult(res);
        }

        public async Task<PolicyReadResult<CfaMode>> ReadCfaModeAsync(CancellationToken cancel)
        {
            const string script =
                "$ErrorActionPreference='Stop'; " +
                "$p=Get-MpPreference; " +
                "Write-Output ([int]$p.EnableControlledFolderAccess)";

            var res = await RunAsync(script, null, cancel).ConfigureAwait(false);
            if (!res.Success)
            {
                return new(false, res.FailureStatus, CfaMode.Unknown, res.ErrorMessage);
            }

            if (int.TryParse(res.StdOut.Trim(), System.Globalization.CultureInfo.InvariantCulture, out var raw))
            {
                return new(true, DefenderPolicyChangeStatus.Applied, CfaPolicy.ParseMode(raw));
            }

            return new(false, DefenderPolicyChangeStatus.Failed, CfaMode.Unknown, $"Unexpected CFA read output: {res.StdOut.Trim()}");
        }

        public async Task<PolicyExecResult> SetCfaModeAsync(CfaMode mode, CancellationToken cancel)
        {
            const string script =
                "$ErrorActionPreference='Stop'; " +
                "Set-MpPreference -EnableControlledFolderAccess ([int]$env:OPCM_CFA_MODE)";

            var res = await RunAsync(
                script,
                new Dictionary<string, string>
                {
                    ["OPCM_CFA_MODE"] = CfaPolicy.ToRawMode(mode).ToString(System.Globalization.CultureInfo.InvariantCulture),
                },
                cancel).ConfigureAwait(false);
            return ToExecResult(res);
        }

        public Task<PolicyReadResult<IReadOnlyList<string>>> ReadCfaProtectedFoldersAsync(CancellationToken cancel) =>
            ReadStringListAsync(
                "$ErrorActionPreference='Stop'; $p=Get-MpPreference; @($p.ControlledFolderAccessProtectedFolders) | ConvertTo-Json -Compress",
                cancel);

        public async Task<PolicyExecResult> AddCfaProtectedFolderAsync(string folderPath, CancellationToken cancel) =>
            ToExecResult(await RunAsync(
                "$ErrorActionPreference='Stop'; Add-MpPreference -ControlledFolderAccessProtectedFolders $env:OPCM_VALUE",
                new Dictionary<string, string> { ["OPCM_VALUE"] = folderPath },
                cancel).ConfigureAwait(false));

        public async Task<PolicyExecResult> RemoveCfaProtectedFolderAsync(string folderPath, CancellationToken cancel) =>
            ToExecResult(await RunAsync(
                "$ErrorActionPreference='Stop'; Remove-MpPreference -ControlledFolderAccessProtectedFolders $env:OPCM_VALUE",
                new Dictionary<string, string> { ["OPCM_VALUE"] = folderPath },
                cancel).ConfigureAwait(false));

        public Task<PolicyReadResult<IReadOnlyList<string>>> ReadCfaAllowedAppsAsync(CancellationToken cancel) =>
            ReadStringListAsync(
                "$ErrorActionPreference='Stop'; $p=Get-MpPreference; @($p.ControlledFolderAccessAllowedApplications) | ConvertTo-Json -Compress",
                cancel);

        public async Task<PolicyExecResult> AddCfaAllowedAppAsync(string executablePath, CancellationToken cancel) =>
            ToExecResult(await RunAsync(
                "$ErrorActionPreference='Stop'; Add-MpPreference -ControlledFolderAccessAllowedApplications $env:OPCM_VALUE",
                new Dictionary<string, string> { ["OPCM_VALUE"] = executablePath },
                cancel).ConfigureAwait(false));

        public async Task<PolicyExecResult> RemoveCfaAllowedAppAsync(string executablePath, CancellationToken cancel) =>
            ToExecResult(await RunAsync(
                "$ErrorActionPreference='Stop'; Remove-MpPreference -ControlledFolderAccessAllowedApplications $env:OPCM_VALUE",
                new Dictionary<string, string> { ["OPCM_VALUE"] = executablePath },
                cancel).ConfigureAwait(false));

        public Task<PolicyReadResult<IReadOnlyList<string>>> ReadExclusionsAsync(DefenderExclusionKind kind, CancellationToken cancel)
        {
            var script = kind switch
            {
                DefenderExclusionKind.Path => "$ErrorActionPreference='Stop'; $p=Get-MpPreference; @($p.ExclusionPath) | ConvertTo-Json -Compress",
                DefenderExclusionKind.Extension => "$ErrorActionPreference='Stop'; $p=Get-MpPreference; @($p.ExclusionExtension) | ConvertTo-Json -Compress",
                DefenderExclusionKind.Process => "$ErrorActionPreference='Stop'; $p=Get-MpPreference; @($p.ExclusionProcess) | ConvertTo-Json -Compress",
                DefenderExclusionKind.IpAddress => "$ErrorActionPreference='Stop'; $p=Get-MpPreference; @($p.ExclusionIpAddress) | ConvertTo-Json -Compress",
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
            };
            return ReadStringListAsync(script, cancel);
        }

        public async Task<PolicyExecResult> AddExclusionAsync(DefenderExclusionKind kind, string value, CancellationToken cancel)
        {
            var script = kind switch
            {
                DefenderExclusionKind.Path => "$ErrorActionPreference='Stop'; Add-MpPreference -ExclusionPath $env:OPCM_VALUE",
                DefenderExclusionKind.Extension => "$ErrorActionPreference='Stop'; Add-MpPreference -ExclusionExtension $env:OPCM_VALUE",
                DefenderExclusionKind.Process => "$ErrorActionPreference='Stop'; Add-MpPreference -ExclusionProcess $env:OPCM_VALUE",
                DefenderExclusionKind.IpAddress => "$ErrorActionPreference='Stop'; Add-MpPreference -ExclusionIpAddress $env:OPCM_VALUE",
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
            };
            return ToExecResult(await RunAsync(
                script,
                new Dictionary<string, string> { ["OPCM_VALUE"] = value },
                cancel).ConfigureAwait(false));
        }

        public async Task<PolicyExecResult> RemoveExclusionAsync(DefenderExclusionKind kind, string value, CancellationToken cancel)
        {
            var script = kind switch
            {
                DefenderExclusionKind.Path => "$ErrorActionPreference='Stop'; Remove-MpPreference -ExclusionPath $env:OPCM_VALUE",
                DefenderExclusionKind.Extension => "$ErrorActionPreference='Stop'; Remove-MpPreference -ExclusionExtension $env:OPCM_VALUE",
                DefenderExclusionKind.Process => "$ErrorActionPreference='Stop'; Remove-MpPreference -ExclusionProcess $env:OPCM_VALUE",
                DefenderExclusionKind.IpAddress => "$ErrorActionPreference='Stop'; Remove-MpPreference -ExclusionIpAddress $env:OPCM_VALUE",
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
            };
            return ToExecResult(await RunAsync(
                script,
                new Dictionary<string, string> { ["OPCM_VALUE"] = value },
                cancel).ConfigureAwait(false));
        }

        private async Task<PolicyReadResult<IReadOnlyList<string>>> ReadStringListAsync(string script, CancellationToken cancel)
        {
            var res = await RunAsync(script, null, cancel).ConfigureAwait(false);
            if (!res.Success)
            {
                return new(false, res.FailureStatus, null, res.ErrorMessage);
            }

            var json = res.StdOut.Trim();
            if (json.Length == 0 || json.Equals("null", StringComparison.OrdinalIgnoreCase))
            {
                return new(true, DefenderPolicyChangeStatus.Applied, []);
            }

            try
            {
                if (json.StartsWith('['))
                {
                    var arr = JsonSerializer.Deserialize<List<string?>>(json) ?? [];
                    return new(true, DefenderPolicyChangeStatus.Applied, arr.Where(s => !string.IsNullOrWhiteSpace(s)).Cast<string>().ToList());
                }

                var single = JsonSerializer.Deserialize<string?>(json);
                return new(
                    true,
                    DefenderPolicyChangeStatus.Applied,
                    string.IsNullOrWhiteSpace(single) ? [] : [single]);
            }
            catch (JsonException ex)
            {
                return new(false, DefenderPolicyChangeStatus.Failed, null, $"Failed to parse Defender list output: {ex.Message}");
            }
        }

        private static PolicyExecResult ToExecResult(ProcessOutcome res) =>
            res.Success
                ? new(true, DefenderPolicyChangeStatus.Applied)
                : new(false, res.FailureStatus, res.ErrorMessage);

        private readonly record struct ProcessOutcome(
            bool Success,
            DefenderPolicyChangeStatus FailureStatus,
            string StdOut,
            string? ErrorMessage);

        private static async Task<ProcessOutcome> RunAsync(
            string constantScript,
            IReadOnlyDictionary<string, string>? envVars,
            CancellationToken cancel)
        {
            var exe = PowerShellExe;
            if (!File.Exists(exe))
            {
                return new(false, DefenderPolicyChangeStatus.Unavailable, string.Empty, "Windows PowerShell executable not found.");
            }

            var startInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add(constantScript);

            if (envVars is not null)
            {
                foreach (var (key, value) in envVars)
                {
                    startInfo.Environment[key] = value;
                }
            }

            try
            {
                using var proc = Process.Start(startInfo);
                if (proc is null)
                {
                    return new(false, DefenderPolicyChangeStatus.Failed, string.Empty, "Failed to start PowerShell process.");
                }

                var stdoutTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
                var stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
                try
                {
                    await proc.WaitForExitAsync(cancel).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            proc.Kill(entireProcessTree: true);
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                    {
                    }

                    throw;
                }

                var stdout = await stdoutTask.ConfigureAwait(false);
                var stderr = (await stderrTask.ConfigureAwait(false)).Trim();

                if (proc.ExitCode == 0)
                {
                    return new(true, DefenderPolicyChangeStatus.Applied, stdout, null);
                }

                var status = ClassifyFailure(stderr);
                return new(false, status, stdout, stderr.Length > 0 ? stderr : $"PowerShell exited with code {proc.ExitCode}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
            {
                return new(false, ClassifyFailure(ex.Message), string.Empty, ex.Message);
            }
        }

        private static DefenderPolicyChangeStatus ClassifyFailure(string? message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return DefenderPolicyChangeStatus.Failed;
            }

            if (message.Contains("Tamper", StringComparison.OrdinalIgnoreCase))
            {
                return DefenderPolicyChangeStatus.TamperProtected;
            }

            if (message.Contains("Access is denied", StringComparison.OrdinalIgnoreCase)
                || message.Contains("AccessDenied", StringComparison.OrdinalIgnoreCase)
                || message.Contains("sufficient permissions", StringComparison.OrdinalIgnoreCase)
                || message.Contains("0x80070005", StringComparison.OrdinalIgnoreCase)
                || message.Contains("0x800106ba", StringComparison.OrdinalIgnoreCase))
            {
                return DefenderPolicyChangeStatus.AccessDenied;
            }

            if (message.Contains("is not recognized as the name of a cmdlet", StringComparison.OrdinalIgnoreCase))
            {
                return DefenderPolicyChangeStatus.Unavailable;
            }

            return DefenderPolicyChangeStatus.Failed;
        }
    }
}
