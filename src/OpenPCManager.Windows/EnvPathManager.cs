using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using OpenPCManager.Core.Tools;

namespace OpenPCManager.Windows;

/// <summary>
/// Read-only analyzer for User and Machine <c>PATH</c> variables with strict atomic JSON backup
/// persistence (bounded rotation, write-time size check, read-back verification, and refuses to
/// overwrite corrupt backup files) and explicit rollback support.
/// </summary>
public sealed partial class EnvPathManager : IEnvPathManager
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxBackupRecords = 50;
    public const long MaxBackupFileBytes = 5 * 1024 * 1024;

    private const uint InvalidFileAttributes = uint.MaxValue;
    private const uint FileAttributeDirectory = 0x10;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorNotReady = 21;
    private const int ErrorSharingViolation = 32;
    private const int ErrorBadNetPath = 53;
    private const int ErrorDevNotExist = 55;
    private const int ErrorBadNetName = 67;
    private const int ErrorInvalidName = 123;
    private const int ErrorDeviceNotConnected = 1167;
    private const int ErrorNetworkUnreachable = 1231;

    private static readonly Regex UnexpandedVarPattern = new(@"%[A-Za-z0-9_().\-\s]+%", RegexOptions.Compiled);

    private const string UserEnvironmentSubKey = @"Environment";
    private const string MachineEnvironmentSubKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string PathValueName = "Path";

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        MaxDepth = 16,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    private readonly Func<EnvPathScope, string?> _readPath;
    private readonly Action<EnvPathScope, string> _writePath;
    private readonly Func<string, string> _expandVariables;
    private readonly Func<string, bool>? _directoryExists;
    private readonly Func<string, EnvPathDirectoryProbeResult>? _directoryProbe;
    private readonly Func<DateTimeOffset> _clock;

    public EnvPathManager(
        Func<EnvPathScope, string?>? readPath = null,
        Action<EnvPathScope, string>? writePath = null,
        Func<string, string>? expandVariables = null,
        Func<string, bool>? directoryExists = null,
        Func<DateTimeOffset>? clock = null,
        Func<string, EnvPathDirectoryProbeResult>? directoryProbe = null)
    {
        _readPath = readPath ?? ReadRegistryPath;
        _writePath = writePath ?? WriteRegistryPath;
        _expandVariables = expandVariables ?? Environment.ExpandEnvironmentVariables;
        _directoryExists = directoryExists;
        _directoryProbe = directoryProbe;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public EnvPathDiagnostics Analyze(EnvPathScope scope)
    {
        var rawPath = _readPath(scope) ?? string.Empty;
        return AnalyzeRaw(scope, rawPath, _expandVariables, _directoryExists, _clock(), _directoryProbe);
    }

    public static EnvPathDiagnostics AnalyzeRaw(
        EnvPathScope scope,
        string? rawPath,
        Func<string, string>? expandVariables = null,
        Func<string, bool>? directoryExists = null,
        DateTimeOffset? analyzedAtUtc = null,
        Func<string, EnvPathDirectoryProbeResult>? directoryProbe = null)
    {
        var expand = expandVariables ?? Environment.ExpandEnvironmentVariables;
        var raw = rawPath ?? string.Empty;

        var parts = raw.Split(';', StringSplitOptions.None);
        var seenNormalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<EnvPathEntryInfo>();
        var entryIndex = 0;

        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var unquoted = trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"'
                ? trimmed[1..^1].Trim()
                : trimmed;

            if (unquoted.Length == 0)
            {
                continue;
            }

            var expanded = expand(unquoted);
            var hasUnexpandedVar = ContainsUnexpandedVariable(expanded);
            var isFullyQualified = !hasUnexpandedVar && IsFullyQualifiedSafe(expanded);
            var normalized = NormalizeEntry(expanded, isFullyQualified);
            var issues = EnvPathEntryIssue.None;

            if (hasUnexpandedVar)
            {
                issues |= EnvPathEntryIssue.UnexpandedVariable;
            }
            else if (!isFullyQualified)
            {
                issues |= EnvPathEntryIssue.RelativePath;
            }
            else
            {
                var probe = ProbeDirectorySafe(expanded, directoryProbe, directoryExists);
                issues |= probe switch
                {
                    EnvPathDirectoryProbeResult.NotFound => EnvPathEntryIssue.MissingDirectory,
                    EnvPathDirectoryProbeResult.AccessDenied => EnvPathEntryIssue.AccessDenied,
                    EnvPathDirectoryProbeResult.UnmountedDrive => EnvPathEntryIssue.UnmountedDrive,
                    EnvPathDirectoryProbeResult.NetworkPath => EnvPathEntryIssue.NetworkPath,
                    _ => EnvPathEntryIssue.None,
                };
            }

            if (!seenNormalized.Add(normalized))
            {
                issues |= EnvPathEntryIssue.Duplicate;
            }

            entries.Add(new EnvPathEntryInfo(entryIndex++, unquoted, expanded, normalized, issues));
        }

        return new EnvPathDiagnostics(
            Scope: scope,
            RawPath: raw,
            Entries: entries.AsReadOnly(),
            AnalyzedAtUtc: (analyzedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime());
    }

    public EnvPathBackupResult CreateBackup(EnvPathScope scope, string backupPath, string? note = null)
    {
        if (!LocalFilePathGuard.TryValidateLocalPathSyntax(backupPath, out var fullPath, out var pathError))
        {
            return new EnvPathBackupResult(false, backupPath, null, pathError);
        }

        if (LocalFilePathGuard.HasReparsePointOnPath(fullPath))
        {
            return new EnvPathBackupResult(false, fullPath, null, "Backup path cannot be or sit beneath a reparse point.");
        }

        var existingRecords = new List<EnvPathBackupRecord>();
        var fileExisted = File.Exists(fullPath);
        if (fileExisted)
        {
            if (!TryLoadBackups(fullPath, out var loaded, out var loadError))
            {
                return new EnvPathBackupResult(
                    false,
                    fullPath,
                    null,
                    $"Refusing to overwrite corrupt or invalid backup file: {loadError}");
            }

            existingRecords.AddRange(loaded);
        }

        string rawPath;
        try
        {
            rawPath = _readPath(scope) ?? string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new EnvPathBackupResult(false, fullPath, null, $"Failed to read PATH for {scope}: {ex.Message}");
        }

        var record = new EnvPathBackupRecord(
            SchemaVersion: CurrentSchemaVersion,
            BackupId: Guid.NewGuid().ToString("N"),
            Scope: scope,
            OriginalRawPath: rawPath,
            CreatedAtUtc: _clock().ToUniversalTime(),
            Note: string.IsNullOrWhiteSpace(note) ? null : note.Trim());

        existingRecords.Add(record);

        // Rotate oldest records so the store stays within both count and size bounds.
        if (existingRecords.Count > MaxBackupRecords)
        {
            existingRecords.RemoveRange(0, existingRecords.Count - MaxBackupRecords);
        }

        string? tempPath = null;
        try
        {
            var document = new EnvPathBackupStoreDocument(CurrentSchemaVersion, existingRecords.AsReadOnly());
            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(document, WriteJsonOptions);

            while (jsonBytes.Length > MaxBackupFileBytes && existingRecords.Count > 1)
            {
                existingRecords.RemoveAt(0);
                document = new EnvPathBackupStoreDocument(CurrentSchemaVersion, existingRecords.AsReadOnly());
                jsonBytes = JsonSerializer.SerializeToUtf8Bytes(document, WriteJsonOptions);
            }

            if (jsonBytes.Length > MaxBackupFileBytes)
            {
                return new EnvPathBackupResult(
                    false,
                    fullPath,
                    null,
                    $"Backup record exceeds maximum allowed size of {MaxBackupFileBytes} bytes.");
            }

            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";

            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(jsonBytes);
                stream.Flush(flushToDisk: true);
            }

            // Read-back verify the staged backup before replacing the live backup store.
            if (!TryLoadBackups(tempPath, out var verified, out var verifyError)
                || !verified.Any(r => string.Equals(r.BackupId, record.BackupId, StringComparison.Ordinal)))
            {
                return new EnvPathBackupResult(
                    false,
                    fullPath,
                    null,
                    $"Backup read-back verification failed: {verifyError ?? "new record missing"}");
            }

            File.Move(tempPath, fullPath, overwrite: fileExisted);
            tempPath = null;
            return new EnvPathBackupResult(true, fullPath, record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new EnvPathBackupResult(false, fullPath, null, $"Failed to write backup file: {ex.Message}");
        }
        finally
        {
            if (tempPath is not null)
            {
                TryDeleteFile(tempPath);
            }
        }
    }

    public bool TryLoadBackups(string backupPath, out IReadOnlyList<EnvPathBackupRecord> records, out string? error)
    {
        records = [];
        error = null;

        if (!LocalFilePathGuard.TryValidateLocalRegularFile(backupPath, out var validatedPath, out error))
        {
            return false;
        }

        error = null;
        try
        {
            var info = new FileInfo(validatedPath);
            if (!info.Exists)
            {
                error = "Backup file does not exist.";
                return false;
            }

            if (info.Length == 0)
            {
                error = "Backup file is empty.";
                return false;
            }

            if (info.Length > MaxBackupFileBytes)
            {
                error = $"Backup file exceeds maximum allowed size of {MaxBackupFileBytes} bytes.";
                return false;
            }

            var bytes = File.ReadAllBytes(validatedPath);
            var doc = JsonSerializer.Deserialize<EnvPathBackupStoreDocument>(bytes, ReadJsonOptions);
            if (doc is null)
            {
                error = "Backup file deserialized to null.";
                return false;
            }

            if (doc.SchemaVersion != CurrentSchemaVersion)
            {
                error = $"Unsupported backup schema version: {doc.SchemaVersion}.";
                return false;
            }

            if (doc.Records is null)
            {
                error = "Backup file is missing the records collection.";
                return false;
            }

            foreach (var rec in doc.Records)
            {
                if (rec is null
                    || rec.SchemaVersion != CurrentSchemaVersion
                    || string.IsNullOrWhiteSpace(rec.BackupId)
                    || rec.OriginalRawPath is null
                    || !Enum.IsDefined(rec.Scope))
                {
                    error = "Backup file contains an invalid record entry.";
                    return false;
                }
            }

            records = doc.Records;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    public EnvPathRollbackResult Rollback(string backupPath, string backupId)
    {
        if (string.IsNullOrWhiteSpace(backupId))
        {
            return new EnvPathRollbackResult(false, EnvPathScope.User, null, "Backup ID is required.");
        }

        if (!TryLoadBackups(backupPath, out var records, out var error))
        {
            return new EnvPathRollbackResult(false, EnvPathScope.User, null, $"Cannot rollback from invalid backup store: {error}");
        }

        var match = records.FirstOrDefault(r => string.Equals(r.BackupId, backupId, StringComparison.Ordinal));
        if (match is null)
        {
            return new EnvPathRollbackResult(false, EnvPathScope.User, null, $"Backup ID '{backupId}' was not found.");
        }

        if (match.OriginalRawPath.Any(static ch => ch < 0x20))
        {
            return new EnvPathRollbackResult(false, match.Scope, null, "Backup PATH value contains illegal control characters.");
        }

        try
        {
            _writePath(match.Scope, match.OriginalRawPath);
            return new EnvPathRollbackResult(true, match.Scope, match.OriginalRawPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new EnvPathRollbackResult(false, match.Scope, null, $"Failed to restore PATH for {match.Scope}: {ex.Message}");
        }
    }

    private static bool IsFullyQualifiedSafe(string value)
    {
        try
        {
            return Path.IsPathFullyQualified(value);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string NormalizeEntry(string expanded, bool isFullyQualified)
    {
        var candidate = expanded.Replace('/', '\\');
        if (isFullyQualified)
        {
            try
            {
                candidate = Path.GetFullPath(candidate);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Fall back to separator-normalized text when a path contains invalid characters.
            }
        }

        var root = string.Empty;
        if (isFullyQualified)
        {
            try
            {
                root = Path.GetPathRoot(candidate) ?? string.Empty;
            }
            catch (ArgumentException)
            {
                root = string.Empty;
            }
        }

        var trimmed = candidate.TrimEnd('\\');
        if (trimmed.Length == 0)
        {
            return candidate;
        }

        if (!string.IsNullOrEmpty(root) && trimmed.Length < root.Length && root.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        return trimmed;
    }

    internal static bool ContainsUnexpandedVariable(string value) =>
        value.IndexOf('%') >= 0 && UnexpandedVarPattern.IsMatch(value);

    private static bool IsUncOrNetworkPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // Extended-length local paths (\\?\C:\...) are NOT network paths.
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)
                && path.Length >= 6
                && char.IsAsciiLetter(path[4])
                && path[5] == ':')
            {
                return false;
            }

            return true;
        }

        try
        {
            var root = Path.GetPathRoot(path);
            if (!string.IsNullOrEmpty(root) && root.Length >= 2 && char.IsAsciiLetter(root[0]) && root[1] == ':')
            {
                var drive = new DriveInfo(root);
                return drive.DriveType == DriveType.Network;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
        }

        return false;
    }

    private static EnvPathDirectoryProbeResult ProbeDirectorySafe(
        string path,
        Func<string, EnvPathDirectoryProbeResult>? customProbe,
        Func<string, bool>? customExists)
    {
        if (customProbe is not null)
        {
            try
            {
                return customProbe(path);
            }
            catch (UnauthorizedAccessException)
            {
                return EnvPathDirectoryProbeResult.AccessDenied;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
            {
                return EnvPathDirectoryProbeResult.UnmountedDrive;
            }
        }

        if (IsUncOrNetworkPath(path))
        {
            return EnvPathDirectoryProbeResult.NetworkPath;
        }

        if (customExists is not null)
        {
            try
            {
                return customExists(path)
                    ? EnvPathDirectoryProbeResult.Exists
                    : EnvPathDirectoryProbeResult.NotFound;
            }
            catch (UnauthorizedAccessException)
            {
                return EnvPathDirectoryProbeResult.AccessDenied;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
            {
                return EnvPathDirectoryProbeResult.UnmountedDrive;
            }
        }

        return ProbeDirectoryNative(path);
    }

    private static EnvPathDirectoryProbeResult ProbeDirectoryNative(string path)
    {
        if (IsUncOrNetworkPath(path))
        {
            return EnvPathDirectoryProbeResult.NetworkPath;
        }

        try
        {
            var root = Path.GetPathRoot(path);
            if (!string.IsNullOrEmpty(root) && root.Length >= 2 && char.IsAsciiLetter(root[0]) && root[1] == ':')
            {
                var drive = new DriveInfo(root);
                if (drive.DriveType == DriveType.Network)
                {
                    return EnvPathDirectoryProbeResult.NetworkPath;
                }

                if (!drive.IsReady)
                {
                    return EnvPathDirectoryProbeResult.UnmountedDrive;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return EnvPathDirectoryProbeResult.UnmountedDrive;
        }

        var attrs = GetFileAttributesW(path);
        if (attrs != InvalidFileAttributes)
        {
            return (attrs & FileAttributeDirectory) != 0
                ? EnvPathDirectoryProbeResult.Exists
                : EnvPathDirectoryProbeResult.NotFound;
        }

        var error = Marshal.GetLastWin32Error();
        return error switch
        {
            ErrorFileNotFound or ErrorPathNotFound or ErrorInvalidName => EnvPathDirectoryProbeResult.NotFound,
            ErrorAccessDenied or ErrorSharingViolation => EnvPathDirectoryProbeResult.AccessDenied,
            ErrorNotReady or ErrorDevNotExist or ErrorDeviceNotConnected => EnvPathDirectoryProbeResult.UnmountedDrive,
            ErrorBadNetPath or ErrorBadNetName or ErrorNetworkUnreachable => EnvPathDirectoryProbeResult.NetworkPath,
            _ => EnvPathDirectoryProbeResult.AccessDenied,
        };
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string lpFileName);

    private static string? ReadRegistryPath(EnvPathScope scope)
    {
        var (hive, subKey) = GetRegistryLocation(scope);
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(subKey, writable: false);
        return key?.GetValue(PathValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    private static void WriteRegistryPath(EnvPathScope scope, string rawPath)
    {
        var (hive, subKey) = GetRegistryLocation(scope);
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(subKey, writable: true)
            ?? throw new IOException($"Registry key '{subKey}' could not be opened for write.");

        var kind = rawPath.Contains('%', StringComparison.Ordinal)
            ? RegistryValueKind.ExpandString
            : RegistryValueKind.String;
        key.SetValue(PathValueName, rawPath, kind);
    }

    private static (RegistryHive Hive, string SubKey) GetRegistryLocation(EnvPathScope scope) => scope switch
    {
        EnvPathScope.User => (RegistryHive.CurrentUser, UserEnvironmentSubKey),
        EnvPathScope.Machine => (RegistryHive.LocalMachine, MachineEnvironmentSubKey),
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unsupported PATH scope."),
    };

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
