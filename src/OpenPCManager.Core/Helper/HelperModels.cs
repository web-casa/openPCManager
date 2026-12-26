using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPCManager.Core.Startup;

namespace OpenPCManager.Core.Helper;

public enum HelperOperation
{
    DisableMachineStartup = 1,
    RestoreMachineStartup = 2,
    EnableDefenderPua = 3,
    RestoreDefenderPua = 4,
}

public enum HelperStatus
{
    Succeeded,
    AlreadyInState,
    Rejected,
    Protected,
    NotFound,
    TamperProtected,
    DefenderInactive,
    ThirdPartyAntivirusActive,
    VerifyFailed,
    AccessDenied,
    NotInstalled,
    Cancelled,
    Failed,
}

public sealed record HelperRequest(
    HelperOperation Operation,
    StartupSourceKind? StartupSource = null,
    string? ValueName = null,
    string? TaskPath = null,
    bool HadPriorApprovedValue = false,
    string? PriorApprovedBase64 = null,
    bool? PriorTaskEnabled = null,
    ProtectionMode? TargetPuaMode = null)
{
    public static HelperRequest DisableMachineStartup(StartupEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return StartupPolicy.IsMachineRegistryOrFolder(entry.Source)
            ? new(HelperOperation.DisableMachineStartup, entry.Source, ValueName: entry.ValueName)
            : new(HelperOperation.DisableMachineStartup, entry.Source, TaskPath: entry.TaskPath);
    }

    public static HelperRequest RestoreMachineStartup(StartupEntry entry, StartupBackupRecord? backup)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (StartupPolicy.IsMachineRegistryOrFolder(entry.Source))
        {
            if (backup is not null)
            {
                return backup.HadPriorApprovedValue && backup.PriorApprovedBase64 is not null
                    ? new(HelperOperation.RestoreMachineStartup, entry.Source, ValueName: entry.ValueName,
                        HadPriorApprovedValue: true, PriorApprovedBase64: backup.PriorApprovedBase64)
                    : new(HelperOperation.RestoreMachineStartup, entry.Source, ValueName: entry.ValueName,
                        HadPriorApprovedValue: false);
            }

            // No local backup (e.g. disabled externally before openPCManager ran): write standard enabled bytes.
            return new(HelperOperation.RestoreMachineStartup, entry.Source, ValueName: entry.ValueName,
                HadPriorApprovedValue: true, PriorApprovedBase64: Convert.ToBase64String(StartupPolicy.BuildEnabledApprovedBytes()));
        }

        return new(HelperOperation.RestoreMachineStartup, entry.Source, TaskPath: entry.TaskPath,
            PriorTaskEnabled: backup?.PriorTaskEnabled ?? true);
    }

    public static HelperRequest EnableDefenderPua() =>
        new(HelperOperation.EnableDefenderPua, TargetPuaMode: ProtectionMode.On);

    public static HelperRequest RestoreDefenderPua(ProtectionMode originalMode) =>
        new(HelperOperation.RestoreDefenderPua, TargetPuaMode: originalMode);

    public bool Validate(out string reason)
    {
        if (!Enum.IsDefined(Operation))
        {
            reason = "Unsupported helper operation.";
            return false;
        }

        if (Operation is HelperOperation.DisableMachineStartup or HelperOperation.RestoreMachineStartup)
        {
            if (TargetPuaMode is not null)
            {
                reason = "Startup operations cannot carry PUA parameters.";
                return false;
            }

            if (StartupSource is not { } source || !Enum.IsDefined(source) || !StartupPolicy.IsMachineSource(source))
            {
                reason = "Only machine-wide startup sources are allowed.";
                return false;
            }

            if (StartupPolicy.IsMachineRegistryOrFolder(source))
            {
                if (!StartupPolicy.IsValidValueName(ValueName) || TaskPath is not null || PriorTaskEnabled is not null)
                {
                    reason = "Invalid machine registry or startup folder target.";
                    return false;
                }

                if (source == StartupSourceKind.StartupFolderMachine
                    && ValueName!.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    reason = "System desktop.ini cannot be modified.";
                    return false;
                }

                if (Operation == HelperOperation.DisableMachineStartup)
                {
                    if (HadPriorApprovedValue || PriorApprovedBase64 is not null)
                    {
                        reason = "Disable request cannot include restore payload.";
                        return false;
                    }
                }
                else
                {
                    if (HadPriorApprovedValue)
                    {
                        if (string.IsNullOrEmpty(PriorApprovedBase64))
                        {
                            reason = "Missing prior StartupApproved bytes.";
                            return false;
                        }

                        byte[] decoded;
                        try
                        {
                            decoded = Convert.FromBase64String(PriorApprovedBase64);
                        }
                        catch (FormatException)
                        {
                            reason = "Invalid Base64 in prior StartupApproved bytes.";
                            return false;
                        }

                        if (decoded.Length is < 12 or > 32)
                        {
                            reason = "Unexpected StartupApproved byte length.";
                            return false;
                        }
                    }
                    else if (PriorApprovedBase64 is not null)
                    {
                        reason = "Unexpected prior StartupApproved payload.";
                        return false;
                    }
                }
            }
            else
            {
                if (!StartupPolicy.IsValidMachineTaskPath(TaskPath) || ValueName is not null || HadPriorApprovedValue || PriorApprovedBase64 is not null)
                {
                    reason = "Invalid machine scheduled task target.";
                    return false;
                }

                if (Operation == HelperOperation.DisableMachineStartup && PriorTaskEnabled is not null)
                {
                    reason = "Disable task request cannot include restore state.";
                    return false;
                }

                if (Operation == HelperOperation.RestoreMachineStartup && PriorTaskEnabled is null)
                {
                    reason = "Restore task request requires explicit prior state.";
                    return false;
                }
            }

            reason = "";
            return true;
        }

        // Defender PUA operations.
        if (StartupSource is not null || ValueName is not null || TaskPath is not null
            || HadPriorApprovedValue || PriorApprovedBase64 is not null || PriorTaskEnabled is not null)
        {
            reason = "PUA operations cannot carry startup parameters.";
            return false;
        }

        if (Operation == HelperOperation.EnableDefenderPua)
        {
            if (TargetPuaMode is not null && TargetPuaMode != ProtectionMode.On)
            {
                reason = "EnableDefenderPua only allows target mode On.";
                return false;
            }
        }
        else if (TargetPuaMode is not { } mode || !Enum.IsDefined(mode))
        {
            reason = "RestoreDefenderPua requires a valid target mode.";
            return false;
        }

        reason = "";
        return true;
    }
}

public sealed record HelperResponse(
    HelperStatus Status,
    string? Detail = null,
    ProtectionMode? PriorPuaMode = null,
    ProtectionMode? ActualPuaMode = null,
    bool? TamperProtected = null);

public sealed record DefenderPuaState(
    bool DefenderActive,
    bool ThirdPartyAntivirusActive,
    bool? TamperProtected,
    ProtectionMode? CurrentMode);

public sealed record AppRuntimeEnvironment(
    bool IsElevated,
    bool IsInstalledBuild,
    string? HelperPath);

public interface IHelperBackend
{
    bool TryFindMachineStartup(StartupSourceKind source, string? valueName, string? taskPath, out StartupEntry? entry);
    bool TryReadMachineApprovedBytes(StartupSourceKind source, string valueName, out byte[]? bytes);
    void WriteMachineApprovedBytes(StartupSourceKind source, string valueName, byte[]? bytes);
    bool TryReadMachineTaskEnabled(string taskPath, out bool enabled);
    void WriteMachineTaskEnabled(string taskPath, bool enabled);
    DefenderPuaState ReadDefenderPuaState();
    bool TrySetDefenderPua(ProtectionMode target, out int errorCode);
    bool SaveOriginalPuaBackupIfAbsent(ProtectionMode originalMode, DateTimeOffset recordedAt);
    DefenderPuaBackupRecord? LoadTrustedPuaBackup();
    void DeleteTrustedPuaBackup();
}

public interface IHelperTransport
{
    bool IsAvailable { get; }
    HelperResponse Send(HelperRequest request, CancellationToken cancel = default);
}

/// <summary>
/// Strict allow-list dispatcher shared by <c>OpenPCManager.Helper</c> and unit tests.
/// Independently re-verifies every target before changing anything.
/// </summary>
public sealed class HelperDispatcher(IHelperBackend backend, TimeProvider clock)
{
    public HelperResponse DispatchRawJson(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.IsEmpty || utf8Json.Length > HelperPipeProtocol.MaxMessageBytes)
        {
            return new(HelperStatus.Rejected, "Invalid request size.");
        }

        HelperRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<HelperRequest>(utf8Json, HelperPipeProtocol.JsonOptions);
        }
        catch (JsonException)
        {
            return new(HelperStatus.Rejected, "Invalid request JSON.");
        }

        return request is null
            ? new(HelperStatus.Rejected, "Empty request.")
            : Dispatch(request);
    }

    public HelperResponse Dispatch(HelperRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Validate(out var reason))
        {
            return new(HelperStatus.Rejected, reason);
        }

        return request.Operation switch
        {
            HelperOperation.DisableMachineStartup => HandleMachineStartup(request, disable: true),
            HelperOperation.RestoreMachineStartup => HandleMachineStartup(request, disable: false),
            HelperOperation.EnableDefenderPua => HandleEnableDefenderPua(),
            HelperOperation.RestoreDefenderPua => HandleRestoreDefenderPua(request.TargetPuaMode!.Value),
            _ => new(HelperStatus.Rejected, "Unsupported helper operation."),
        };
    }

    private HelperResponse HandleMachineStartup(HelperRequest request, bool disable)
    {
        var source = request.StartupSource!.Value;
        try
        {
            if (!backend.TryFindMachineStartup(source, request.ValueName, request.TaskPath, out var entry) || entry is null)
            {
                return new(HelperStatus.NotFound, "Startup entry was not found.");
            }

            if (entry.Scope != StartupScope.Machine || entry.Source != source)
            {
                return new(HelperStatus.Rejected, "Target scope mismatch.");
            }

            if (entry.IsProtected || StartupPolicy.IsProtected(entry.Source, entry.Name, entry.Command, entry.TaskPath))
            {
                return new(HelperStatus.Protected, "Protected system startup entry cannot be modified.");
            }

            if (StartupPolicy.IsMachineRegistryOrFolder(source))
            {
                var valueName = request.ValueName!;
                if (disable)
                {
                    if (backend.TryReadMachineApprovedBytes(source, valueName, out var current)
                        && StartupPolicy.ParseApprovedState(current) == StartupEntryState.Disabled)
                    {
                        return new(HelperStatus.AlreadyInState);
                    }

                    backend.WriteMachineApprovedBytes(source, valueName, StartupPolicy.BuildDisabledApprovedBytes(clock.GetUtcNow()));
                    backend.TryReadMachineApprovedBytes(source, valueName, out var readBack);
                    return StartupPolicy.ParseApprovedState(readBack) == StartupEntryState.Disabled
                        ? new(HelperStatus.Succeeded)
                        : new(HelperStatus.VerifyFailed, "StartupApproved read-back mismatch.");
                }

                byte[]? restoreBytes = request.HadPriorApprovedValue
                    ? Convert.FromBase64String(request.PriorApprovedBase64!)
                    : null;
                backend.WriteMachineApprovedBytes(source, valueName, restoreBytes);
                backend.TryReadMachineApprovedBytes(source, valueName, out var afterRestore);
                var expected = StartupPolicy.ParseApprovedState(restoreBytes);
                return StartupPolicy.ParseApprovedState(afterRestore) == expected
                    ? new(HelperStatus.Succeeded)
                    : new(HelperStatus.VerifyFailed, "StartupApproved restore read-back mismatch.");
            }

            var taskPath = request.TaskPath!;
            if (!backend.TryReadMachineTaskEnabled(taskPath, out var currentEnabled))
            {
                return new(HelperStatus.NotFound, "Scheduled task was not found.");
            }

            var targetEnabled = !disable && request.PriorTaskEnabled!.Value;
            if (currentEnabled == targetEnabled)
            {
                return new(HelperStatus.AlreadyInState);
            }

            backend.WriteMachineTaskEnabled(taskPath, targetEnabled);
            return backend.TryReadMachineTaskEnabled(taskPath, out var readBackEnabled) && readBackEnabled == targetEnabled
                ? new(HelperStatus.Succeeded)
                : new(HelperStatus.VerifyFailed, "Scheduled task read-back mismatch.");
        }
        catch (UnauthorizedAccessException)
        {
            return new(HelperStatus.AccessDenied);
        }
        catch (Exception e) when (e is IOException or FormatException)
        {
            return new(HelperStatus.Failed, e.Message);
        }
    }

    private HelperResponse HandleEnableDefenderPua()
    {
        try
        {
            var before = backend.ReadDefenderPuaState();
            if (before.ThirdPartyAntivirusActive)
            {
                return new(HelperStatus.ThirdPartyAntivirusActive,
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: before.CurrentMode, TamperProtected: before.TamperProtected);
            }

            if (!before.DefenderActive)
            {
                return new(HelperStatus.DefenderInactive,
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: before.CurrentMode, TamperProtected: before.TamperProtected);
            }

            if (before.CurrentMode == ProtectionMode.On)
            {
                return new(HelperStatus.AlreadyInState,
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: before.CurrentMode, TamperProtected: before.TamperProtected);
            }

            if (before.CurrentMode is not (ProtectionMode.Off or ProtectionMode.Audit))
            {
                return new(HelperStatus.Failed, "Could not read current Defender PUA mode before changing.",
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: before.CurrentMode, TamperProtected: before.TamperProtected);
            }

            bool createdBackup;
            try
            {
                createdBackup = backend.SaveOriginalPuaBackupIfAbsent(before.CurrentMode.Value, clock.GetUtcNow());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(HelperStatus.Failed, "Could not record admin-trusted Defender PUA backup.",
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: before.CurrentMode, TamperProtected: before.TamperProtected);
            }

            var ok = backend.TrySetDefenderPua(ProtectionMode.On, out var errorCode);
            var after = backend.ReadDefenderPuaState();
            if (after.CurrentMode == ProtectionMode.On)
            {
                return new(HelperStatus.Succeeded,
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: after.CurrentMode, TamperProtected: after.TamperProtected);
            }

            if (createdBackup)
            {
                TryDeleteTrustedPuaBackup();
            }

            if (after.TamperProtected == true || before.TamperProtected == true)
            {
                return new(HelperStatus.TamperProtected,
                    Detail: ok ? "Read-back unchanged under Tamper Protection." : $"WMI error {errorCode}",
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: after.CurrentMode, TamperProtected: true);
            }

            return new(HelperStatus.VerifyFailed,
                Detail: ok ? "Read-back did not match target PUA mode." : $"WMI error {errorCode}",
                PriorPuaMode: before.CurrentMode, ActualPuaMode: after.CurrentMode, TamperProtected: after.TamperProtected);
        }
        catch (UnauthorizedAccessException)
        {
            return new(HelperStatus.AccessDenied);
        }
        catch (Exception e) when (e is IOException)
        {
            return new(HelperStatus.Failed, e.Message);
        }
    }

    private HelperResponse HandleRestoreDefenderPua(ProtectionMode requestedMode)
    {
        try
        {
            var before = backend.ReadDefenderPuaState();
            if (before.ThirdPartyAntivirusActive)
            {
                return new(HelperStatus.ThirdPartyAntivirusActive,
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: before.CurrentMode, TamperProtected: before.TamperProtected);
            }

            if (!before.DefenderActive)
            {
                return new(HelperStatus.DefenderInactive,
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: before.CurrentMode, TamperProtected: before.TamperProtected);
            }

            var trusted = backend.LoadTrustedPuaBackup();
            if (trusted is null)
            {
                return new(HelperStatus.Rejected, "No admin-trusted Defender PUA backup exists.",
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: before.CurrentMode, TamperProtected: before.TamperProtected);
            }

            if (requestedMode != trusted.OriginalMode)
            {
                return new(HelperStatus.Rejected, "Requested PUA restore mode does not match the admin-trusted backup.",
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: before.CurrentMode, TamperProtected: before.TamperProtected);
            }

            var target = trusted.OriginalMode;
            if (before.CurrentMode == target)
            {
                TryDeleteTrustedPuaBackup();
                return new(HelperStatus.AlreadyInState,
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: before.CurrentMode, TamperProtected: before.TamperProtected);
            }

            var ok = backend.TrySetDefenderPua(target, out var errorCode);
            var after = backend.ReadDefenderPuaState();
            if (after.CurrentMode == target)
            {
                TryDeleteTrustedPuaBackup();
                return new(HelperStatus.Succeeded,
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: after.CurrentMode, TamperProtected: after.TamperProtected);
            }

            if (after.TamperProtected == true || before.TamperProtected == true)
            {
                return new(HelperStatus.TamperProtected,
                    Detail: ok ? "Read-back unchanged under Tamper Protection." : $"WMI error {errorCode}",
                    PriorPuaMode: before.CurrentMode, ActualPuaMode: after.CurrentMode, TamperProtected: true);
            }

            return new(HelperStatus.VerifyFailed,
                Detail: ok ? "Read-back did not match target PUA mode." : $"WMI error {errorCode}",
                PriorPuaMode: before.CurrentMode, ActualPuaMode: after.CurrentMode, TamperProtected: after.TamperProtected);
        }
        catch (UnauthorizedAccessException)
        {
            return new(HelperStatus.AccessDenied);
        }
        catch (Exception e) when (e is IOException)
        {
            return new(HelperStatus.Failed, e.Message);
        }
    }

    private void TryDeleteTrustedPuaBackup()
    {
        try
        {
            backend.DeleteTrustedPuaBackup();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public static class HelperPipeProtocol
{
    public const int MaxMessageBytes = 16 * 1024;
    private const string PipePrefix = "openpcmanager-helper-";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    public static string CreatePipeName() =>
        PipePrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public static bool IsValidPipeName(string? name) =>
        name is { Length: 53 }
        && name.StartsWith(PipePrefix, StringComparison.Ordinal)
        && name.AsSpan(PipePrefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0;

    public static byte[] SerializeRequest(HelperRequest request) =>
        JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions);

    public static byte[] SerializeResponse(HelperResponse response) =>
        JsonSerializer.SerializeToUtf8Bytes(response, JsonOptions);

    public static HelperResponse? DeserializeResponse(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.IsEmpty || utf8Json.Length > MaxMessageBytes)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<HelperResponse>(utf8Json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static void WriteFramed(Stream stream, ReadOnlySpan<byte> payload)
    {
        if (payload.Length is <= 0 or > MaxMessageBytes)
        {
            throw new IOException("Helper IPC message size is out of bounds.");
        }

        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        stream.Write(header);
        stream.Write(payload);
        stream.Flush();
    }

    public static byte[] ReadFramed(Stream stream)
    {
        Span<byte> header = stackalloc byte[4];
        stream.ReadExactly(header);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxMessageBytes)
        {
            throw new IOException("Helper IPC frame length is invalid.");
        }

        var buffer = new byte[length];
        stream.ReadExactly(buffer);
        return buffer;
    }
}

public static class InstallLayout
{
    public const string InstallFolderName = "openPCManager";
    public const string AppFileName = "openPCManager.exe";
    public const string HelperFileName = "OpenPCManager.Helper.exe";

    public static bool IsTrustedInstalledAppPath(
        string? appPath,
        string? programFilesPath,
        Func<string, string?> canonicalize,
        Func<string, bool> hasReparsePointOnPath)
    {
        ArgumentNullException.ThrowIfNull(canonicalize);
        ArgumentNullException.ThrowIfNull(hasReparsePointOnPath);

        if (string.IsNullOrWhiteSpace(appPath) || string.IsNullOrWhiteSpace(programFilesPath)
            || !Path.IsPathFullyQualified(appPath) || !Path.IsPathFullyQualified(programFilesPath))
        {
            return false;
        }

        var canonProgramFiles = canonicalize(programFilesPath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var canonApp = canonicalize(appPath);
        if (string.IsNullOrEmpty(canonProgramFiles) || string.IsNullOrEmpty(canonApp))
        {
            return false;
        }

        var expectedDir = Path.Combine(canonProgramFiles, InstallFolderName);
        var expectedApp = Path.Combine(expectedDir, AppFileName);
        if (!string.Equals(canonApp, expectedApp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !hasReparsePointOnPath(canonProgramFiles)
            && !hasReparsePointOnPath(expectedDir)
            && !hasReparsePointOnPath(canonApp);
    }

    public static bool IsTrustedInstalledHelperPath(
        string? helperPath,
        string? programFilesPath,
        Func<string, string?> canonicalize,
        Func<string, bool> hasReparsePointOnPath)
    {
        ArgumentNullException.ThrowIfNull(canonicalize);
        ArgumentNullException.ThrowIfNull(hasReparsePointOnPath);

        if (string.IsNullOrWhiteSpace(helperPath) || string.IsNullOrWhiteSpace(programFilesPath)
            || !Path.IsPathFullyQualified(helperPath) || !Path.IsPathFullyQualified(programFilesPath))
        {
            return false;
        }

        var canonProgramFiles = canonicalize(programFilesPath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var canonHelper = canonicalize(helperPath);
        if (string.IsNullOrEmpty(canonProgramFiles) || string.IsNullOrEmpty(canonHelper))
        {
            return false;
        }

        var expectedDir = Path.Combine(canonProgramFiles, InstallFolderName);
        var expectedHelper = Path.Combine(expectedDir, HelperFileName);
        if (!string.Equals(canonHelper, expectedHelper, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !hasReparsePointOnPath(canonProgramFiles)
            && !hasReparsePointOnPath(expectedDir)
            && !hasReparsePointOnPath(canonHelper);
    }

    public static string? ResolveInstalledHelper(
        string? appProcessPath,
        string? programFilesPath,
        Func<string, string?> canonicalize,
        Func<string, bool> hasReparsePointOnPath,
        Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(canonicalize);
        ArgumentNullException.ThrowIfNull(hasReparsePointOnPath);
        ArgumentNullException.ThrowIfNull(fileExists);

        if (string.IsNullOrWhiteSpace(appProcessPath) || string.IsNullOrWhiteSpace(programFilesPath)
            || !Path.IsPathFullyQualified(appProcessPath) || !Path.IsPathFullyQualified(programFilesPath))
        {
            return null;
        }

        var canonProgramFiles = canonicalize(programFilesPath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var canonApp = canonicalize(appProcessPath);
        if (string.IsNullOrEmpty(canonProgramFiles) || string.IsNullOrEmpty(canonApp))
        {
            return null;
        }

        var expectedDir = Path.Combine(canonProgramFiles, InstallFolderName);
        var appDir = Path.GetDirectoryName(canonApp)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.Equals(appDir, expectedDir, StringComparison.OrdinalIgnoreCase)
            || hasReparsePointOnPath(canonApp))
        {
            return null;
        }

        var candidateHelper = Path.Combine(expectedDir, HelperFileName);
        if (!fileExists(candidateHelper))
        {
            return null;
        }

        return IsTrustedInstalledHelperPath(candidateHelper, canonProgramFiles, canonicalize, hasReparsePointOnPath)
            ? canonicalize(candidateHelper)
            : null;
    }
}
