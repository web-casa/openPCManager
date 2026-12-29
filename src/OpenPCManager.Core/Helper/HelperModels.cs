using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Hardening;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Repair;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Services;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.SystemClean;
using OpenPCManager.Core.Tools;

namespace OpenPCManager.Core.Helper;

public enum DefenderPolicyActionKind
{
    SetAsrRule,
    SetCfaMode,
    AddCfaProtectedFolder,
    RemoveCfaProtectedFolder,
    AddCfaAllowedApp,
    RemoveCfaAllowedApp,
    RemoveExclusion,
    RollbackBackup,
}

public enum HelperOperation
{
    DisableMachineStartup = 1,
    RestoreMachineStartup = 2,
    EnableDefenderPua = 3,
    RestoreDefenderPua = 4,
    RemoveMachineLeftover = 5,
    RestoreMachineLeftover = 6,
    DisableBrokenService = 7,
    RestoreServiceStart = 8,
    ApplyHardening = 9,
    RestoreHardening = 10,
    DisableMachineContextMenu = 11,
    EnableMachineContextMenu = 12,
    ReadStorageReliability = 13,
    CleanSystemCache = 14,
    DisableThirdPartyService = 15,
    RestoreThirdPartyService = 16,
    RunRepairAction = 17,
    ApplyMachineEnvPath = 18,
    RestoreMachineEnvPath = 19,
    SaveHostsFile = 20,
    RestoreHostsSnapshot = 21,
    ApplyDefenderPolicy = 22,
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
    ProtectionMode? TargetPuaMode = null,
    LeftoverKind? LeftoverKind = null,
    string? LeftoverId = null,
    string? RegistrySubKey = null,
    string? ServiceName = null,
    string? HardeningId = null,
    string? ContextMenuId = null,
    SystemCacheTargetId? SystemCacheTarget = null,
    RepairActionId? RepairAction = null,
    string? EnvPathValue = null,
    string? BackupId = null,
    string? HostsContent = null,
    bool AllowCriticalHostsDomains = false,
    DefenderPolicyActionKind? DefenderAction = null,
    string? DefenderTarget = null,
    int? DefenderModeValue = null,
    DefenderExclusionKind? DefenderExclusionKind = null,
    string? ExpectedOriginalEnvPathHash = null)
{
    public const int MaxEnvPathChars = 32_767;
    public const int MaxHostsContentChars = 192 * 1024;
    public const int MaxBackupIdLength = 128;
    public const int MaxDefenderTargetChars = 1024;

    public static bool IsSafeBackupId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > MaxBackupIdLength)
        {
            return false;
        }

        if (id[0] == '.' || id[^1] == '.' || id.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var ch in id)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidEnvPathValue(string? value) =>
        value is not null && value.Length <= MaxEnvPathChars && !value.Any(static ch => ch < 0x20);
    public static HelperRequest DisableMachineStartup(StartupEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return StartupPolicy.IsMachineRegistryOrFolder(entry.Source)
            ? new(HelperOperation.DisableMachineStartup, entry.Source, ValueName: entry.ValueName)
            : new(HelperOperation.DisableMachineStartup, entry.Source, TaskPath: entry.TaskPath);
    }

    public static HelperRequest RestoreMachineStartup(StartupEntry entry, StartupBackupRecord? backup = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _ = backup;
        // Restore state is loaded strictly inside the elevated helper from its admin-trusted
        // %ProgramData%\openPCManager\startup-backups store; never trust client-supplied bytes.
        return StartupPolicy.IsMachineRegistryOrFolder(entry.Source)
            ? new(HelperOperation.RestoreMachineStartup, entry.Source, ValueName: entry.ValueName)
            : new(HelperOperation.RestoreMachineStartup, entry.Source, TaskPath: entry.TaskPath);
    }

    public static HelperRequest EnableDefenderPua() =>
        new(HelperOperation.EnableDefenderPua, TargetPuaMode: ProtectionMode.On);

    public static HelperRequest RestoreDefenderPua(ProtectionMode originalMode) =>
        new(HelperOperation.RestoreDefenderPua, TargetPuaMode: originalMode);

    public static HelperRequest RemoveMachineLeftover(LeftoverItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Kind switch
        {
            Leftovers.LeftoverKind.ContextMenuMachine => new(
                HelperOperation.RemoveMachineLeftover,
                LeftoverKind: item.Kind,
                LeftoverId: item.Id,
                RegistrySubKey: item.RegistrySubKey),
            Leftovers.LeftoverKind.StartupRunMachine => new(
                HelperOperation.RemoveMachineLeftover,
                LeftoverKind: item.Kind,
                LeftoverId: item.Id,
                RegistrySubKey: item.RegistrySubKey,
                ValueName: item.ValueName),
            Leftovers.LeftoverKind.ScheduledTaskMachine => new(
                HelperOperation.RemoveMachineLeftover,
                LeftoverKind: item.Kind,
                LeftoverId: item.Id,
                TaskPath: item.TaskPath),
            _ => throw new ArgumentException($"Unsupported machine leftover kind: {item.Kind}", nameof(item)),
        };
    }

    public static HelperRequest RestoreMachineLeftover(string leftoverId) =>
        new(HelperOperation.RestoreMachineLeftover, LeftoverId: leftoverId);

    public static HelperRequest DisableBrokenService(LeftoverItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new(
            HelperOperation.DisableBrokenService,
            LeftoverKind: Leftovers.LeftoverKind.BrokenService,
            LeftoverId: item.Id,
            ServiceName: item.ServiceName);
    }

    public static HelperRequest RestoreServiceStart(string leftoverId) =>
        new(HelperOperation.RestoreServiceStart, LeftoverId: leftoverId);

    public static HelperRequest ApplyHardening(string hardeningId) =>
        new(HelperOperation.ApplyHardening, HardeningId: hardeningId);

    public static HelperRequest RestoreHardening(string hardeningId) =>
        new(HelperOperation.RestoreHardening, HardeningId: hardeningId);

    public static HelperRequest DisableMachineContextMenu(ContextMenuEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new(HelperOperation.DisableMachineContextMenu, RegistrySubKey: entry.RegistrySubKey, ContextMenuId: entry.Id);
    }

    public static HelperRequest EnableMachineContextMenu(ContextMenuEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new(HelperOperation.EnableMachineContextMenu, RegistrySubKey: entry.RegistrySubKey, ContextMenuId: entry.Id);
    }

    public static HelperRequest ReadStorageReliability() =>
        new(HelperOperation.ReadStorageReliability);

    public static HelperRequest CleanSystemCache(SystemCacheTargetId target) =>
        new(HelperOperation.CleanSystemCache, SystemCacheTarget: target);

    public static HelperRequest DisableThirdPartyService(string serviceName) =>
        new(HelperOperation.DisableThirdPartyService, ServiceName: serviceName);

    public static HelperRequest RestoreThirdPartyService(string serviceName) =>
        new(HelperOperation.RestoreThirdPartyService, ServiceName: serviceName);

    public static HelperRequest RunRepairAction(RepairActionId action) =>
        new(HelperOperation.RunRepairAction, RepairAction: action);

    public static HelperRequest ApplyMachineEnvPath(string envPathValue, string? expectedOriginalHash = null) =>
        new(HelperOperation.ApplyMachineEnvPath, EnvPathValue: envPathValue, ExpectedOriginalEnvPathHash: expectedOriginalHash);

    public static HelperRequest RestoreMachineEnvPath(string backupId) =>
        new(HelperOperation.RestoreMachineEnvPath, BackupId: backupId);

    public static HelperRequest SaveHostsFile(string hostsContent, bool allowCriticalDomains = false) =>
        new(HelperOperation.SaveHostsFile, HostsContent: hostsContent, AllowCriticalHostsDomains: allowCriticalDomains);

    public static HelperRequest RestoreHostsSnapshot(string snapshotId, bool allowCriticalDomains = false) =>
        new(HelperOperation.RestoreHostsSnapshot, BackupId: snapshotId, AllowCriticalHostsDomains: allowCriticalDomains);

    public static HelperRequest ApplyDefenderPolicy(
        DefenderPolicyActionKind action,
        string? target = null,
        int? modeValue = null,
        DefenderExclusionKind? exclusionKind = null,
        string? backupId = null) =>
        new(
            HelperOperation.ApplyDefenderPolicy,
            DefenderAction: action,
            DefenderTarget: target,
            DefenderModeValue: modeValue,
            DefenderExclusionKind: exclusionKind,
            BackupId: backupId);

    private bool HasLegacyFields() =>
        StartupSource is not null || ValueName is not null || TaskPath is not null
        || HadPriorApprovedValue || PriorApprovedBase64 is not null || PriorTaskEnabled is not null
        || TargetPuaMode is not null || LeftoverKind is not null || LeftoverId is not null
        || RegistrySubKey is not null || ServiceName is not null || HardeningId is not null
        || ContextMenuId is not null || SystemCacheTarget is not null || RepairAction is not null;

    private bool HasV051Fields() =>
        EnvPathValue is not null || BackupId is not null || HostsContent is not null
        || AllowCriticalHostsDomains || DefenderAction is not null || DefenderTarget is not null
        || DefenderModeValue is not null || DefenderExclusionKind is not null;

    public bool Validate(out string reason)
    {
        if (!Enum.IsDefined(Operation))
        {
            reason = "Unsupported helper operation.";
            return false;
        }

        if (Operation == HelperOperation.ApplyMachineEnvPath)
        {
            if (HasLegacyFields() || BackupId is not null || HostsContent is not null
                || AllowCriticalHostsDomains || DefenderAction is not null || DefenderTarget is not null
                || DefenderModeValue is not null || DefenderExclusionKind is not null)
            {
                reason = "ApplyMachineEnvPath accepts only EnvPathValue and optional ExpectedOriginalEnvPathHash.";
                return false;
            }

            if (ExpectedOriginalEnvPathHash is not null
                && (ExpectedOriginalEnvPathHash.Length != 64
                    || ExpectedOriginalEnvPathHash.AsSpan().IndexOfAnyExcept("0123456789abcdefABCDEF") >= 0))
            {
                reason = "Invalid ExpectedOriginalEnvPathHash.";
                return false;
            }

            if (!IsValidEnvPathValue(EnvPathValue))
            {
                reason = "Invalid machine PATH value.";
                return false;
            }

            reason = "";
            return true;
        }

        if (Operation == HelperOperation.RestoreMachineEnvPath)
        {
            if (HasLegacyFields() || EnvPathValue is not null || HostsContent is not null
                || AllowCriticalHostsDomains || DefenderAction is not null || DefenderTarget is not null
                || DefenderModeValue is not null || DefenderExclusionKind is not null)
            {
                reason = "RestoreMachineEnvPath accepts only BackupId.";
                return false;
            }

            if (!IsSafeBackupId(BackupId))
            {
                reason = "Invalid backup identifier.";
                return false;
            }

            reason = "";
            return true;
        }

        if (Operation == HelperOperation.SaveHostsFile)
        {
            if (HasLegacyFields() || EnvPathValue is not null || BackupId is not null
                || DefenderAction is not null || DefenderTarget is not null
                || DefenderModeValue is not null || DefenderExclusionKind is not null)
            {
                reason = "SaveHostsFile accepts only HostsContent and optional AllowCriticalHostsDomains.";
                return false;
            }

            if (HostsContent is null || HostsContent.Length > MaxHostsContentChars || HostsContent.Contains('\0'))
            {
                reason = "Invalid hosts file content.";
                return false;
            }

            reason = "";
            return true;
        }

        if (Operation == HelperOperation.RestoreHostsSnapshot)
        {
            if (HasLegacyFields() || EnvPathValue is not null || HostsContent is not null
                || DefenderAction is not null || DefenderTarget is not null
                || DefenderModeValue is not null || DefenderExclusionKind is not null)
            {
                reason = "RestoreHostsSnapshot accepts only BackupId and optional AllowCriticalHostsDomains.";
                return false;
            }

            if (!IsSafeBackupId(BackupId))
            {
                reason = "Invalid hosts snapshot identifier.";
                return false;
            }

            reason = "";
            return true;
        }

        if (Operation == HelperOperation.ApplyDefenderPolicy)
        {
            if (HasLegacyFields() || EnvPathValue is not null || HostsContent is not null || AllowCriticalHostsDomains)
            {
                reason = "ApplyDefenderPolicy accepts only Defender policy parameters.";
                return false;
            }

            if (DefenderAction is not { } action || !Enum.IsDefined(action))
            {
                reason = "Invalid Defender policy action.";
                return false;
            }

            switch (action)
            {
                case DefenderPolicyActionKind.SetAsrRule:
                    if (!AsrCatalog.TryNormalizeGuid(DefenderTarget, out _)
                        || DefenderModeValue is not { } asrRaw
                        || !AsrCatalog.IsValidActionMode(AsrCatalog.ParseMode(asrRaw))
                        || DefenderExclusionKind is not null
                        || BackupId is not null)
                    {
                        reason = "SetAsrRule requires a valid ASR rule GUID and mode value.";
                        return false;
                    }

                    break;

                case DefenderPolicyActionKind.SetCfaMode:
                    if (DefenderTarget is not null
                        || DefenderModeValue is not { } cfaRaw
                        || !CfaPolicy.IsValidMode(CfaPolicy.ParseMode(cfaRaw))
                        || DefenderExclusionKind is not null
                        || BackupId is not null)
                    {
                        reason = "SetCfaMode requires only a valid CFA mode value.";
                        return false;
                    }

                    break;

                case DefenderPolicyActionKind.AddCfaProtectedFolder:
                    if (!CfaPolicy.ValidateProtectedFolder(DefenderTarget).IsValid
                        || DefenderModeValue is not null
                        || DefenderExclusionKind is not null
                        || BackupId is not null)
                    {
                        reason = "AddCfaProtectedFolder requires a valid protected folder path.";
                        return false;
                    }

                    break;

                case DefenderPolicyActionKind.RemoveCfaProtectedFolder:
                    if (!IsValidDefenderBasicTarget(DefenderTarget)
                        || DefenderModeValue is not null
                        || DefenderExclusionKind is not null
                        || BackupId is not null)
                    {
                        reason = "RemoveCfaProtectedFolder requires a valid folder path.";
                        return false;
                    }

                    break;

                case DefenderPolicyActionKind.AddCfaAllowedApp:
                    if (!CfaPolicy.ValidateAllowedApp(DefenderTarget).IsValid
                        || DefenderModeValue is not null
                        || DefenderExclusionKind is not null
                        || BackupId is not null)
                    {
                        reason = "AddCfaAllowedApp requires a valid executable path.";
                        return false;
                    }

                    break;

                case DefenderPolicyActionKind.RemoveCfaAllowedApp:
                    if (!IsValidDefenderBasicTarget(DefenderTarget)
                        || DefenderModeValue is not null
                        || DefenderExclusionKind is not null
                        || BackupId is not null)
                    {
                        reason = "RemoveCfaAllowedApp requires a valid executable path.";
                        return false;
                    }

                    break;

                case DefenderPolicyActionKind.RemoveExclusion:
                    if (DefenderExclusionKind is not { } exKind
                        || !Enum.IsDefined(exKind)
                        || !IsValidDefenderBasicTarget(DefenderTarget)
                        || DefenderModeValue is not null
                        || BackupId is not null)
                    {
                        reason = "RemoveExclusion requires a valid exclusion kind and target value.";
                        return false;
                    }

                    break;

                case DefenderPolicyActionKind.RollbackBackup:
                    if (!IsSafeBackupId(BackupId)
                        || DefenderTarget is not null
                        || DefenderModeValue is not null
                        || DefenderExclusionKind is not null)
                    {
                        reason = "RollbackBackup requires only a valid backup identifier.";
                        return false;
                    }

                    break;

                default:
                    reason = "Unsupported Defender policy action.";
                    return false;
            }

            reason = "";
            return true;
        }

        if (HasV051Fields())
        {
            reason = "Unexpected v0.5.1 helper parameters.";
            return false;
        }

        if (Operation == HelperOperation.RunRepairAction)
        {
            if (StartupSource is not null || ValueName is not null || TaskPath is not null
                || HadPriorApprovedValue || PriorApprovedBase64 is not null || PriorTaskEnabled is not null
                || TargetPuaMode is not null || LeftoverKind is not null || LeftoverId is not null
                || RegistrySubKey is not null || ServiceName is not null || HardeningId is not null
                || ContextMenuId is not null || SystemCacheTarget is not null)
            {
                reason = "RunRepairAction accepts only RepairAction.";
                return false;
            }

            if (RepairAction is not { } action || !RepairBoxCatalog.IsValidAction(action))
            {
                reason = "Invalid repair action.";
                return false;
            }

            reason = "";
            return true;
        }

        if (RepairAction is not null)
        {
            reason = "Unexpected repair action parameter.";
            return false;
        }

        if (Operation is HelperOperation.DisableThirdPartyService or HelperOperation.RestoreThirdPartyService)
        {
            if (StartupSource is not null || ValueName is not null || TaskPath is not null
                || HadPriorApprovedValue || PriorApprovedBase64 is not null || PriorTaskEnabled is not null
                || TargetPuaMode is not null || LeftoverKind is not null || LeftoverId is not null
                || RegistrySubKey is not null || HardeningId is not null || ContextMenuId is not null
                || SystemCacheTarget is not null)
            {
                reason = "Third-party service operations accept only ServiceName.";
                return false;
            }

            if (!ThirdPartyServicePolicy.IsValidServiceName(ServiceName))
            {
                reason = "Invalid service name.";
                return false;
            }

            reason = "";
            return true;
        }

        if (Operation == HelperOperation.CleanSystemCache)
        {
            if (StartupSource is not null || ValueName is not null || TaskPath is not null
                || HadPriorApprovedValue || PriorApprovedBase64 is not null || PriorTaskEnabled is not null
                || TargetPuaMode is not null || LeftoverKind is not null || LeftoverId is not null
                || RegistrySubKey is not null || ServiceName is not null || HardeningId is not null
                || ContextMenuId is not null)
            {
                reason = "CleanSystemCache accepts only SystemCacheTarget.";
                return false;
            }

            if (SystemCacheTarget is not { } target || !SystemCachePolicy.IsValidTarget(target))
            {
                reason = "Invalid system cache target.";
                return false;
            }

            reason = "";
            return true;
        }

        if (SystemCacheTarget is not null)
        {
            reason = "Unexpected system cache parameter.";
            return false;
        }

        if (Operation == HelperOperation.ReadStorageReliability)
        {
            if (StartupSource is not null || ValueName is not null || TaskPath is not null
                || HadPriorApprovedValue || PriorApprovedBase64 is not null || PriorTaskEnabled is not null
                || TargetPuaMode is not null || LeftoverKind is not null || LeftoverId is not null
                || RegistrySubKey is not null || ServiceName is not null || HardeningId is not null
                || ContextMenuId is not null)
            {
                reason = "ReadStorageReliability accepts no parameters.";
                return false;
            }

            reason = "";
            return true;
        }

        if (Operation is HelperOperation.ApplyHardening or HelperOperation.RestoreHardening)
        {
            if (StartupSource is not null || ValueName is not null || TaskPath is not null
                || HadPriorApprovedValue || PriorApprovedBase64 is not null || PriorTaskEnabled is not null
                || TargetPuaMode is not null || LeftoverKind is not null || LeftoverId is not null
                || RegistrySubKey is not null || ServiceName is not null || ContextMenuId is not null)
            {
                reason = "Hardening operations accept only HardeningId.";
                return false;
            }

            if (!HardeningCatalog.IsMachineHelperItem(HardeningId))
            {
                reason = "Invalid machine hardening item ID.";
                return false;
            }

            reason = "";
            return true;
        }

        if (Operation is HelperOperation.DisableMachineContextMenu or HelperOperation.EnableMachineContextMenu)
        {
            if (StartupSource is not null || ValueName is not null || TaskPath is not null
                || HadPriorApprovedValue || PriorApprovedBase64 is not null || PriorTaskEnabled is not null
                || TargetPuaMode is not null || LeftoverKind is not null || LeftoverId is not null
                || ServiceName is not null || HardeningId is not null)
            {
                reason = "Context-menu operations accept only ContextMenuId and RegistrySubKey.";
                return false;
            }

            if (!ContextMenuPolicy.IsSafeSubKey(RegistrySubKey)
                || !ContextMenuPolicy.IsValidId(ContextMenuId)
                || ContextMenuId != ContextMenuPolicy.MakeId(ContextMenuScope.Machine, RegistrySubKey!))
            {
                reason = "Invalid machine context-menu target.";
                return false;
            }

            reason = "";
            return true;
        }

        if (HardeningId is not null || ContextMenuId is not null)
        {
            reason = "Unexpected hardening or context-menu parameters.";
            return false;
        }

        if (Operation is HelperOperation.DisableMachineStartup or HelperOperation.RestoreMachineStartup)
        {
            if (TargetPuaMode is not null || LeftoverKind is not null || LeftoverId is not null
                || RegistrySubKey is not null || ServiceName is not null)
            {
                reason = "Startup operations cannot carry PUA or leftover parameters.";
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

                if (HadPriorApprovedValue || PriorApprovedBase64 is not null)
                {
                    reason = "Startup operations cannot carry client-supplied restore bytes; backups are managed by the helper.";
                    return false;
                }
            }
            else
            {
                if (!StartupPolicy.IsValidMachineTaskPath(TaskPath) || ValueName is not null || HadPriorApprovedValue || PriorApprovedBase64 is not null)
                {
                    reason = "Invalid machine scheduled task target.";
                    return false;
                }

                if (PriorTaskEnabled is not null)
                {
                    reason = "Task startup operations cannot carry client-supplied restore state; backups are managed by the helper.";
                    return false;
                }
            }

            reason = "";
            return true;
        }

        if (Operation is HelperOperation.EnableDefenderPua or HelperOperation.RestoreDefenderPua)
        {
            if (StartupSource is not null || ValueName is not null || TaskPath is not null
                || HadPriorApprovedValue || PriorApprovedBase64 is not null || PriorTaskEnabled is not null
                || LeftoverKind is not null || LeftoverId is not null || RegistrySubKey is not null || ServiceName is not null)
            {
                reason = "PUA operations cannot carry startup or leftover parameters.";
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

        // Leftover & broken-service operations cannot carry startup or PUA parameters.
        if (StartupSource is not null || HadPriorApprovedValue || PriorApprovedBase64 is not null
            || PriorTaskEnabled is not null || TargetPuaMode is not null)
        {
            reason = "Leftover operations cannot carry startup or PUA parameters.";
            return false;
        }

        if (!LeftoverPolicy.IsValidLeftoverId(LeftoverId))
        {
            reason = "Invalid leftover identifier.";
            return false;
        }

        if (Operation is HelperOperation.RestoreMachineLeftover or HelperOperation.RestoreServiceStart)
        {
            if (LeftoverKind is not null || RegistrySubKey is not null || ValueName is not null
                || TaskPath is not null || ServiceName is not null)
            {
                reason = "Restore operations accept only a leftover ID and load state from admin-trusted backups.";
                return false;
            }

            reason = "";
            return true;
        }

        if (Operation == HelperOperation.DisableBrokenService)
        {
            if ((LeftoverKind is not null && LeftoverKind != Leftovers.LeftoverKind.BrokenService)
                || RegistrySubKey is not null || ValueName is not null || TaskPath is not null)
            {
                reason = "DisableBrokenService accepts only a leftover ID and service name.";
                return false;
            }

            if (!LeftoverPolicy.IsSafeServiceName(ServiceName))
            {
                reason = "Invalid service name.";
                return false;
            }

            reason = "";
            return true;
        }

        // RemoveMachineLeftover
        if (ServiceName is not null || LeftoverKind is not { } loKind || !Enum.IsDefined(loKind))
        {
            reason = "Invalid machine leftover kind.";
            return false;
        }

        switch (loKind)
        {
            case Leftovers.LeftoverKind.ContextMenuMachine:
                if (!LeftoverPolicy.IsSafeMachineContextMenuSubKey(RegistrySubKey) || ValueName is not null || TaskPath is not null)
                {
                    reason = "Invalid machine context-menu registry subkey.";
                    return false;
                }

                break;

            case Leftovers.LeftoverKind.StartupRunMachine:
                if (!LeftoverPolicy.IsSafeMachineRunSubKey(RegistrySubKey) || !StartupPolicy.IsValidValueName(ValueName) || TaskPath is not null)
                {
                    reason = "Invalid machine Run registry target.";
                    return false;
                }

                break;

            case Leftovers.LeftoverKind.ScheduledTaskMachine:
                if (!StartupPolicy.IsValidMachineTaskPath(TaskPath) || RegistrySubKey is not null || ValueName is not null)
                {
                    reason = "Invalid machine scheduled task target.";
                    return false;
                }

                break;

            default:
                reason = "Only machine context-menu, Run, or scheduled-task leftovers can be removed via RemoveMachineLeftover.";
                return false;
        }

        reason = "";
        return true;
    }

    private static bool IsValidDefenderBasicTarget(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= MaxDefenderTargetChars
        && !value.Any(char.IsControl);
}

public sealed record HelperResponse(
    HelperStatus Status,
    string? Detail = null,
    ProtectionMode? PriorPuaMode = null,
    ProtectionMode? ActualPuaMode = null,
    bool? TamperProtected = null,
    IReadOnlyList<DiskReliabilityInfo>? StorageReliability = null,
    SystemCacheCleanResult? SystemCacheResult = null,
    RepairExecutionResult? RepairResult = null,
    DefenderPolicyChangeResult? DefenderPolicyResult = null,
    HostsSaveResult? HostsResult = null,
    EnvPathRollbackResult? EnvPathResult = null,
    string? BackupId = null);

public sealed record DefenderPuaState(
    bool DefenderActive,
    bool ThirdPartyAntivirusActive,
    bool? TamperProtected,
    ProtectionMode? CurrentMode);

public sealed record AppRuntimeEnvironment(
    bool IsElevated,
    bool IsInstalledBuild,
    string? HelperPath,
    bool IsPackagedMsix = false);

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

    bool SaveTrustedStartupBackupIfAbsent(StartupBackupRecord record);
    StartupBackupRecord? LoadTrustedStartupBackup(string entryId);
    void DeleteTrustedStartupBackup(string entryId);

    bool TryFindMachineLeftover(LeftoverKind kind, string? registrySubKey, string? valueName, string? taskPath, string? serviceName, out LeftoverItem? item);
    TargetCheckOutcome VerifyMachineLeftoverTargetMissing(LeftoverItem item);
    bool TrySnapshotMachineKey(string subKey, out RegistryKeySnapshot? snapshot);
    bool TrySnapshotMachineRunValue(string subKey, string valueName, out RegistryValueSnapshot? snapshot);
    bool MachineKeyExists(string subKey);
    bool MachineRunValueExists(string subKey, string valueName);
    void DeleteMachineKeyTree(string subKey);
    void DeleteMachineRunValue(string subKey, string valueName);
    void RestoreMachineKey(string subKey, RegistryKeySnapshot snapshot);
    void RestoreMachineRunValue(string subKey, RegistryValueSnapshot snapshot);
    bool TryReadServiceConfig(string serviceName, out int serviceType, out int startValue, out int? delayedAutoStart);
    void WriteServiceStartConfig(string serviceName, int startValue, int? delayedAutoStart, bool updateDelayedAutoStart = false);
    bool SaveTrustedLeftoverBackupIfAbsent(LeftoverBackupRecord record);
    LeftoverBackupRecord? LoadTrustedLeftoverBackup(string leftoverId);
    void DeleteTrustedLeftoverBackup(string leftoverId);

    // M4 machine hardening (default implementations preserve existing Stage 4/5 test stubs).
    bool TryReadMachineHardeningState(string id, out bool hadValue, out int? value, out bool defenderActive, out bool thirdPartyAv, out bool? tamperProtected)
    {
        hadValue = false;
        value = null;
        defenderActive = false;
        thirdPartyAv = false;
        tamperProtected = null;
        return false;
    }

    bool TryWriteMachineHardening(string id, int? value, out int errorCode)
    {
        errorCode = -1;
        return false;
    }

    bool SaveTrustedHardeningBackupIfAbsent(HardeningBackupRecord record) => false;
    HardeningBackupRecord? LoadTrustedHardeningBackup(string id) => null;
    void DeleteTrustedHardeningBackup(string id) { }

    // M4 machine context menu.
    bool TryReadMachineContextMenu(string subKey, out string verbName, out string displayName, out string command, out bool hasLegacyDisable, out string? kind, out string? base64)
    {
        verbName = "";
        displayName = "";
        command = "";
        hasLegacyDisable = false;
        kind = null;
        base64 = null;
        return false;
    }

    void WriteMachineContextMenuLegacyDisable(string subKey, bool setEmpty, string? restoreKind = null, string? restoreBase64 = null) =>
        throw new NotSupportedException("Machine context-menu writer not implemented.");

    bool SaveTrustedContextMenuBackupIfAbsent(ContextMenuBackupRecord record) => false;
    ContextMenuBackupRecord? LoadTrustedContextMenuBackup(string id) => null;
    void DeleteTrustedContextMenuBackup(string id) { }

    // v0.4 M2 elevated read-only disk reliability (MSFT_StorageReliabilityCounter / NVMe health log).
    IReadOnlyList<DiskReliabilityInfo> ReadStorageReliability() => [];

    // v0.5 M1 elevated curated system cache cleanup (WU Download / Delivery Optimization / DISM StartComponentCleanup).
    SystemCacheCleanResult CleanSystemCache(SystemCacheTargetId target, CancellationToken cancel = default) =>
        new(target, HelperStatus.Failed, 0, 0, 0, "Not implemented.");

    // v0.5 Wave 1 elevated third-party service disable/restore (backup in %ProgramData%\openPCManager).
    ServiceActionResult DisableThirdPartyService(string serviceName, CancellationToken cancel = default) =>
        new(false, serviceName, null, null, "Not implemented.");

    ServiceActionResult RestoreThirdPartyService(string serviceName, CancellationToken cancel = default) =>
        new(false, serviceName, null, null, "Not implemented.");

    // v0.7 Wave 3 elevated allow-listed Windows repair box execution.
    RepairExecutionResult RunRepairAction(RepairActionId actionId, CancellationToken cancel = default) =>
        new(actionId, RepairExecutionStatus.Failed, -1, "Not implemented.", "", Error: "Not implemented.");

    // v0.5.1 elevated Machine PATH apply/restore (backup in %ProgramData%\openPCManager\envpath-backups).
    (HelperStatus Status, EnvPathRollbackResult Result, string? BackupId) ApplyMachineEnvPath(string newRawPath) =>
        (HelperStatus.Failed, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, "Not implemented."), null);

    (HelperStatus Status, EnvPathRollbackResult Result, string? BackupId) ApplyMachineEnvPath(string newRawPath, string? expectedOriginalHash) =>
        ApplyMachineEnvPath(newRawPath);

    (HelperStatus Status, EnvPathRollbackResult Result) RestoreMachineEnvPath(string backupId) =>
        (HelperStatus.Failed, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, "Not implemented."));

    // v0.5.1 elevated hosts file save/restore (backup in %ProgramData%\openPCManager\hosts-backups).
    (HelperStatus Status, HostsSaveResult Result) SaveHostsFile(string content, bool allowCriticalDomains) =>
        (HelperStatus.Failed, new HostsSaveResult(false, null, [], "Not implemented."));

    (HelperStatus Status, HostsSaveResult Result) RestoreHostsSnapshot(string snapshotId, bool allowCriticalDomains) =>
        (HelperStatus.Failed, new HostsSaveResult(false, null, [], "Not implemented."));

    // v0.5.1 elevated Defender policy mutation (backup in %ProgramData%\openPCManager\DefenderBackups).
    DefenderPolicyChangeResult ApplyDefenderPolicy(
        DefenderPolicyActionKind action,
        string? target,
        int? modeValue,
        DefenderExclusionKind? exclusionKind,
        string? backupId,
        CancellationToken cancel = default) =>
        new(DefenderPolicyChangeStatus.Failed, target ?? backupId ?? action.ToString(), ErrorMessage: "Not implemented.");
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
    public HelperResponse DispatchRawJson(ReadOnlySpan<byte> utf8Json) =>
        DispatchRawJsonCancellable(utf8Json, CancellationToken.None);

    public HelperResponse DispatchRawJsonCancellable(ReadOnlySpan<byte> utf8Json, CancellationToken cancel)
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
            : DispatchCancellable(request, cancel);
    }

    public HelperResponse Dispatch(HelperRequest request) =>
        DispatchCancellable(request, CancellationToken.None);

    public HelperResponse DispatchCancellable(HelperRequest request, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Validate(out var reason))
        {
            return new(HelperStatus.Rejected, reason);
        }

        try
        {
            return request.Operation switch
            {
                HelperOperation.DisableMachineStartup => HandleMachineStartup(request, disable: true),
                HelperOperation.RestoreMachineStartup => HandleMachineStartup(request, disable: false),
                HelperOperation.EnableDefenderPua => HandleEnableDefenderPua(),
                HelperOperation.RestoreDefenderPua => HandleRestoreDefenderPua(request.TargetPuaMode!.Value),
                HelperOperation.RemoveMachineLeftover => HandleRemoveMachineLeftover(request),
                HelperOperation.RestoreMachineLeftover => HandleRestoreMachineLeftover(request.LeftoverId!),
                HelperOperation.DisableBrokenService => HandleDisableBrokenService(request),
                HelperOperation.RestoreServiceStart => HandleRestoreServiceStart(request.LeftoverId!),
                HelperOperation.ApplyHardening => HandleApplyHardening(request.HardeningId!),
                HelperOperation.RestoreHardening => HandleRestoreHardening(request.HardeningId!),
                HelperOperation.DisableMachineContextMenu => HandleMachineContextMenu(request, disable: true),
                HelperOperation.EnableMachineContextMenu => HandleMachineContextMenu(request, disable: false),
                HelperOperation.ReadStorageReliability => HandleReadStorageReliability(),
                HelperOperation.CleanSystemCache => HandleCleanSystemCache(request.SystemCacheTarget!.Value, cancel),
                HelperOperation.DisableThirdPartyService => HandleThirdPartyService(request.ServiceName!, restore: false),
                HelperOperation.RestoreThirdPartyService => HandleThirdPartyService(request.ServiceName!, restore: true),
                HelperOperation.RunRepairAction => HandleRunRepairAction(request.RepairAction!.Value, cancel),
                HelperOperation.ApplyMachineEnvPath => HandleApplyMachineEnvPath(request.EnvPathValue!, request.ExpectedOriginalEnvPathHash),
                HelperOperation.RestoreMachineEnvPath => HandleRestoreMachineEnvPath(request.BackupId!),
                HelperOperation.SaveHostsFile => HandleSaveHostsFile(request.HostsContent!, request.AllowCriticalHostsDomains),
                HelperOperation.RestoreHostsSnapshot => HandleRestoreHostsSnapshot(request.BackupId!, request.AllowCriticalHostsDomains),
                HelperOperation.ApplyDefenderPolicy => HandleApplyDefenderPolicy(request, cancel),
                _ => new(HelperStatus.Rejected, "Unsupported helper operation."),
            };
        }
        catch (UnauthorizedAccessException)
        {
            return new(HelperStatus.AccessDenied);
        }
        catch (Exception e) when (e is IOException or FormatException or ArgumentException or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new(HelperStatus.Failed, e.Message);
        }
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
                    var hadCurrent = backend.TryReadMachineApprovedBytes(source, valueName, out var current);
                    if (hadCurrent && StartupPolicy.ParseApprovedState(current) == StartupEntryState.Disabled)
                    {
                        return new(HelperStatus.AlreadyInState);
                    }

                    bool createdBackup;
                    try
                    {
                        createdBackup = backend.SaveTrustedStartupBackupIfAbsent(new StartupBackupRecord(
                            entry.Id, entry.Name, entry.Source, entry.Location, entry.ValueName, null,
                            hadCurrent, current is not null ? Convert.ToBase64String(current) : null, null, clock.GetUtcNow()));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        return new(HelperStatus.Failed, "Could not save admin-trusted startup backup.");
                    }

                    try
                    {
                        backend.WriteMachineApprovedBytes(source, valueName, StartupPolicy.BuildDisabledApprovedBytes(clock.GetUtcNow()));
                        backend.TryReadMachineApprovedBytes(source, valueName, out var readBack);
                        if (StartupPolicy.ParseApprovedState(readBack) == StartupEntryState.Disabled)
                        {
                            return new(HelperStatus.Succeeded);
                        }

                        if (createdBackup)
                        {
                            TryDeleteTrustedStartupBackup(entry.Id);
                        }

                        return new(HelperStatus.VerifyFailed, "StartupApproved read-back mismatch.");
                    }
                    catch
                    {
                        if (createdBackup)
                        {
                            TryDeleteTrustedStartupBackup(entry.Id);
                        }

                        throw;
                    }
                }

                var backup = backend.LoadTrustedStartupBackup(entry.Id);
                byte[]? restoreBytes = backup is null
                    ? StartupPolicy.BuildEnabledApprovedBytes()
                    : backup.HadPriorApprovedValue && backup.PriorApprovedBase64 is not null
                        ? Convert.FromBase64String(backup.PriorApprovedBase64)
                        : null;
                backend.WriteMachineApprovedBytes(source, valueName, restoreBytes);
                backend.TryReadMachineApprovedBytes(source, valueName, out var afterRestore);
                var expected = StartupPolicy.ParseApprovedState(restoreBytes);
                if (StartupPolicy.ParseApprovedState(afterRestore) == expected)
                {
                    TryDeleteTrustedStartupBackup(entry.Id);
                    return new(HelperStatus.Succeeded);
                }

                return new(HelperStatus.VerifyFailed, "StartupApproved restore read-back mismatch.");
            }

            var taskPath = request.TaskPath!;
            if (!backend.TryReadMachineTaskEnabled(taskPath, out var currentEnabled))
            {
                return new(HelperStatus.NotFound, "Scheduled task was not found.");
            }

            if (disable)
            {
                if (!currentEnabled)
                {
                    return new(HelperStatus.AlreadyInState);
                }

                bool createdTaskBackup;
                try
                {
                    createdTaskBackup = backend.SaveTrustedStartupBackupIfAbsent(new StartupBackupRecord(
                        entry.Id, entry.Name, entry.Source, entry.Location, entry.ValueName, entry.TaskPath,
                        false, null, currentEnabled, clock.GetUtcNow()));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return new(HelperStatus.Failed, "Could not save admin-trusted task startup backup.");
                }

                try
                {
                    backend.WriteMachineTaskEnabled(taskPath, false);
                    if (backend.TryReadMachineTaskEnabled(taskPath, out var readBackEnabled) && !readBackEnabled)
                    {
                        return new(HelperStatus.Succeeded);
                    }

                    if (createdTaskBackup)
                    {
                        TryDeleteTrustedStartupBackup(entry.Id);
                    }

                    return new(HelperStatus.VerifyFailed, "Scheduled task read-back mismatch.");
                }
                catch
                {
                    if (createdTaskBackup)
                    {
                        TryDeleteTrustedStartupBackup(entry.Id);
                    }

                    throw;
                }
            }

            var taskBackup = backend.LoadTrustedStartupBackup(entry.Id);
            var targetEnabled = taskBackup?.PriorTaskEnabled ?? true;
            if (currentEnabled == targetEnabled)
            {
                TryDeleteTrustedStartupBackup(entry.Id);
                return new(HelperStatus.AlreadyInState);
            }

            backend.WriteMachineTaskEnabled(taskPath, targetEnabled);
            if (backend.TryReadMachineTaskEnabled(taskPath, out var restoredEnabled) && restoredEnabled == targetEnabled)
            {
                TryDeleteTrustedStartupBackup(entry.Id);
                return new(HelperStatus.Succeeded);
            }

            return new(HelperStatus.VerifyFailed, "Scheduled task read-back mismatch.");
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

    private HelperResponse HandleRemoveMachineLeftover(HelperRequest request)
    {
        var kind = request.LeftoverKind!.Value;
        try
        {
            if (!backend.TryFindMachineLeftover(kind, request.RegistrySubKey, request.ValueName, request.TaskPath, null, out var item)
                || item is null)
            {
                return new(HelperStatus.NotFound, "Machine leftover entry was not found.");
            }

            if (item.Scope != LeftoverScope.Machine || item.Kind != kind
                || !string.Equals(item.Id, request.LeftoverId, StringComparison.Ordinal))
            {
                return new(HelperStatus.Rejected, "Target leftover identity mismatch.");
            }

            if (LeftoverPolicy.IsProtectedTargetOrName(item.Name, item.MissingTarget, item.TaskPath))
            {
                return new(HelperStatus.Protected, "Protected system leftover cannot be modified.");
            }

            if (backend.VerifyMachineLeftoverTargetMissing(item) != TargetCheckOutcome.ConfirmedMissing)
            {
                return new(HelperStatus.Rejected, "Target executable exists or cannot be confirmed missing.");
            }

            var now = clock.GetUtcNow();
            var expires = now + LeftoverPolicy.Retention;
            LeftoverBackupRecord record;

            if (kind == LeftoverKind.ContextMenuMachine)
            {
                if (!backend.TrySnapshotMachineKey(item.RegistrySubKey, out var keySnap) || keySnap is null)
                {
                    return new(HelperStatus.Failed, "Could not snapshot machine context-menu key.");
                }

                record = new LeftoverBackupRecord(
                    item.Id, item.Name, item.Kind, item.Scope, item.Location, item.MissingTarget,
                    "HKLM", item.RegistrySubKey, null, keySnap, null,
                    null, null, null, null, null, now, expires);
            }
            else if (kind == LeftoverKind.StartupRunMachine)
            {
                if (item.ValueName is null
                    || !backend.TrySnapshotMachineRunValue(item.RegistrySubKey, item.ValueName, out var valSnap)
                    || valSnap is null)
                {
                    return new(HelperStatus.Failed, "Could not snapshot machine Run value.");
                }

                record = new LeftoverBackupRecord(
                    item.Id, item.Name, item.Kind, item.Scope, item.Location, item.MissingTarget,
                    "HKLM", item.RegistrySubKey, item.ValueName, null, valSnap,
                    null, null, null, null, null, now, expires);
            }
            else if (kind == LeftoverKind.ScheduledTaskMachine && item.TaskPath is { } taskPath)
            {
                if (!backend.TryReadMachineTaskEnabled(taskPath, out var priorEnabled))
                {
                    return new(HelperStatus.NotFound, "Scheduled task was not found.");
                }

                if (!priorEnabled)
                {
                    return new(HelperStatus.AlreadyInState);
                }

                record = new LeftoverBackupRecord(
                    item.Id, item.Name, item.Kind, item.Scope, item.Location, item.MissingTarget,
                    "TaskScheduler", taskPath, null, null, null,
                    taskPath, priorEnabled, null, null, null, now, expires);
            }
            else
            {
                return new(HelperStatus.Rejected, "Unsupported machine leftover kind.");
            }

            bool createdBackup;
            try
            {
                createdBackup = backend.SaveTrustedLeftoverBackupIfAbsent(record);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(HelperStatus.Failed, "Could not save admin-trusted leftover backup.");
            }

            try
            {
                bool verified;
                if (kind == LeftoverKind.ContextMenuMachine)
                {
                    backend.DeleteMachineKeyTree(item.RegistrySubKey);
                    verified = !backend.MachineKeyExists(item.RegistrySubKey);
                }
                else if (kind == LeftoverKind.StartupRunMachine)
                {
                    backend.DeleteMachineRunValue(item.RegistrySubKey, item.ValueName!);
                    verified = !backend.MachineRunValueExists(item.RegistrySubKey, item.ValueName!);
                }
                else
                {
                    backend.WriteMachineTaskEnabled(item.TaskPath!, enabled: false);
                    verified = backend.TryReadMachineTaskEnabled(item.TaskPath!, out var afterEnabled) && !afterEnabled;
                }

                if (!verified)
                {
                    if (createdBackup)
                    {
                        TryDeleteTrustedLeftoverBackup(record.Id);
                    }

                    return new(HelperStatus.VerifyFailed, "Machine leftover read-back mismatch.");
                }

                return new(HelperStatus.Succeeded);
            }
            catch
            {
                if (createdBackup)
                {
                    TryDeleteTrustedLeftoverBackup(record.Id);
                }

                throw;
            }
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

    private HelperResponse HandleRestoreMachineLeftover(string leftoverId)
    {
        try
        {
            var backup = backend.LoadTrustedLeftoverBackup(leftoverId);
            if (backup is null)
            {
                return new(HelperStatus.Rejected, "No admin-trusted leftover backup exists.");
            }

            if (backup.Scope != LeftoverScope.Machine || !string.Equals(backup.Id, leftoverId, StringComparison.Ordinal))
            {
                return new(HelperStatus.Rejected, "Trusted leftover backup scope or identity mismatch.");
            }

            if (backup.Kind == LeftoverKind.ContextMenuMachine)
            {
                if (backup.KeySnapshot is null || !LeftoverPolicy.IsSafeMachineContextMenuSubKey(backup.RegistrySubKey))
                {
                    return new(HelperStatus.Rejected, "Trusted context-menu backup is invalid.");
                }

                backend.RestoreMachineKey(backup.RegistrySubKey, backup.KeySnapshot);
                if (!backend.MachineKeyExists(backup.RegistrySubKey))
                {
                    return new(HelperStatus.VerifyFailed, "Machine context-menu restore read-back mismatch.");
                }

                TryDeleteTrustedLeftoverBackup(backup.Id);
                return new(HelperStatus.Succeeded);
            }

            if (backup.Kind == LeftoverKind.StartupRunMachine)
            {
                if (backup.ValueSnapshot is null
                    || !LeftoverPolicy.IsSafeMachineRunSubKey(backup.RegistrySubKey)
                    || !StartupPolicy.IsValidValueName(backup.ValueName))
                {
                    return new(HelperStatus.Rejected, "Trusted Run backup is invalid.");
                }

                backend.RestoreMachineRunValue(backup.RegistrySubKey, backup.ValueSnapshot);
                if (!backend.MachineRunValueExists(backup.RegistrySubKey, backup.ValueName!))
                {
                    return new(HelperStatus.VerifyFailed, "Machine Run restore read-back mismatch.");
                }

                TryDeleteTrustedLeftoverBackup(backup.Id);
                return new(HelperStatus.Succeeded);
            }

            if (backup.Kind == LeftoverKind.ScheduledTaskMachine)
            {
                if (!StartupPolicy.IsValidMachineTaskPath(backup.TaskPath) || backup.PriorTaskEnabled is not { } targetEnabled)
                {
                    return new(HelperStatus.Rejected, "Trusted task backup is invalid.");
                }

                if (!backend.TryReadMachineTaskEnabled(backup.TaskPath!, out var currentEnabled))
                {
                    return new(HelperStatus.NotFound, "Scheduled task was not found.");
                }

                if (currentEnabled == targetEnabled)
                {
                    TryDeleteTrustedLeftoverBackup(backup.Id);
                    return new(HelperStatus.AlreadyInState);
                }

                backend.WriteMachineTaskEnabled(backup.TaskPath!, targetEnabled);
                if (!backend.TryReadMachineTaskEnabled(backup.TaskPath!, out var afterEnabled) || afterEnabled != targetEnabled)
                {
                    return new(HelperStatus.VerifyFailed, "Scheduled task restore read-back mismatch.");
                }

                TryDeleteTrustedLeftoverBackup(backup.Id);
                return new(HelperStatus.Succeeded);
            }

            return new(HelperStatus.Rejected, "Backup does not represent a machine leftover.");
        }
        catch (UnauthorizedAccessException)
        {
            return new(HelperStatus.AccessDenied);
        }
        catch (Exception e) when (e is IOException or FormatException or ArgumentException)
        {
            return new(HelperStatus.Failed, e.Message);
        }
    }

    private HelperResponse HandleDisableBrokenService(HelperRequest request)
    {
        var serviceName = request.ServiceName!;
        try
        {
            if (!backend.TryFindMachineLeftover(LeftoverKind.BrokenService, null, null, null, serviceName, out var item)
                || item is null)
            {
                return new(HelperStatus.NotFound, "Service was not found.");
            }

            if (item.Scope != LeftoverScope.Machine || item.Kind != LeftoverKind.BrokenService
                || !string.Equals(item.Id, request.LeftoverId, StringComparison.Ordinal))
            {
                return new(HelperStatus.Rejected, "Target service identity mismatch.");
            }

            if (!LeftoverPolicy.IsSafeServiceName(serviceName)
                || LeftoverPolicy.IsProtectedTargetOrName(item.Name, item.MissingTarget, serviceName))
            {
                return new(HelperStatus.Protected, "Protected system service cannot be modified.");
            }

            if (!backend.TryReadServiceConfig(serviceName, out var serviceType, out var priorStart, out var priorDelayed))
            {
                return new(HelperStatus.NotFound, "Service registry entry was not found.");
            }

            if (serviceType is not (0x10 or 0x20))
            {
                return new(HelperStatus.Protected, "Only Win32 services may be disabled; drivers are never touched.");
            }

            if (priorStart == 4)
            {
                return new(HelperStatus.AlreadyInState);
            }

            if (backend.VerifyMachineLeftoverTargetMissing(item) != TargetCheckOutcome.ConfirmedMissing)
            {
                return new(HelperStatus.Rejected, "Service executable exists or cannot be confirmed missing.");
            }

            var now = clock.GetUtcNow();
            var record = new LeftoverBackupRecord(
                item.Id, item.Name, LeftoverKind.BrokenService, LeftoverScope.Machine,
                item.Location, item.MissingTarget, "HKLM", item.RegistrySubKey, null, null, null,
                null, null, serviceName, priorStart, priorDelayed, now, now + LeftoverPolicy.Retention);

            bool createdBackup;
            try
            {
                createdBackup = backend.SaveTrustedLeftoverBackupIfAbsent(record);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(HelperStatus.Failed, "Could not save admin-trusted service backup.");
            }

            try
            {
                // Disable only (Start = 4). Services are never deleted.
                backend.WriteServiceStartConfig(serviceName, startValue: 4, delayedAutoStart: null, updateDelayedAutoStart: false);
                if (!backend.TryReadServiceConfig(serviceName, out _, out var afterStart, out _) || afterStart != 4)
                {
                    if (createdBackup)
                    {
                        TryDeleteTrustedLeftoverBackup(record.Id);
                    }

                    return new(HelperStatus.VerifyFailed, "Service disable read-back mismatch.");
                }

                return new(HelperStatus.Succeeded);
            }
            catch
            {
                if (createdBackup)
                {
                    TryDeleteTrustedLeftoverBackup(record.Id);
                }

                throw;
            }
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

    private HelperResponse HandleRestoreServiceStart(string leftoverId)
    {
        try
        {
            var backup = backend.LoadTrustedLeftoverBackup(leftoverId);
            if (backup is null)
            {
                return new(HelperStatus.Rejected, "No admin-trusted service backup exists.");
            }

            if (backup.Scope != LeftoverScope.Machine
                || backup.Kind != LeftoverKind.BrokenService
                || !string.Equals(backup.Id, leftoverId, StringComparison.Ordinal)
                || !LeftoverPolicy.IsSafeServiceName(backup.ServiceName)
                || backup.PriorServiceStart is not (>= 0 and <= 4))
            {
                return new(HelperStatus.Rejected, "Trusted service backup is invalid.");
            }

            var serviceName = backup.ServiceName!;
            if (!backend.TryReadServiceConfig(serviceName, out var serviceType, out _, out _))
            {
                return new(HelperStatus.NotFound, "Service registry entry was not found.");
            }

            if (serviceType is not (0x10 or 0x20))
            {
                return new(HelperStatus.Protected, "Only Win32 services may be restored; drivers are never touched.");
            }

            backend.WriteServiceStartConfig(serviceName, backup.PriorServiceStart.Value, backup.PriorServiceDelayedAutoStart, updateDelayedAutoStart: true);
            if (!backend.TryReadServiceConfig(serviceName, out _, out var afterStart, out var afterDelayed)
                || afterStart != backup.PriorServiceStart.Value
                || afterDelayed != backup.PriorServiceDelayedAutoStart)
            {
                return new(HelperStatus.VerifyFailed, "Service restore read-back mismatch.");
            }

            TryDeleteTrustedLeftoverBackup(backup.Id);
            return new(HelperStatus.Succeeded);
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

    private HelperResponse HandleApplyHardening(string id)
    {
        var def = HardeningCatalog.Find(id);
        if (def is null || !HardeningCatalog.IsMachineHelperItem(id))
        {
            return new(HelperStatus.Rejected, "Invalid machine hardening item.");
        }

        if (!backend.TryReadMachineHardeningState(id, out var hadPrior, out var priorValue, out var defenderActive, out var thirdPartyAv, out var tamper))
        {
            return new(HelperStatus.Failed, "Could not read current hardening state.");
        }

        if (def.UsesDefender)
        {
            if (thirdPartyAv) return new(HelperStatus.ThirdPartyAntivirusActive, TamperProtected: tamper);
            if (!defenderActive) return new(HelperStatus.DefenderInactive, TamperProtected: tamper);
            if (!hadPrior || priorValue is null)
            {
                return new(HelperStatus.Failed, "Current Defender preference value is unavailable.", TamperProtected: tamper);
            }
        }

        if (HardeningCatalog.IsHardenedRawValue(id, hadPrior, priorValue))
        {
            return new(HelperStatus.AlreadyInState, TamperProtected: tamper);
        }

        bool createdBackup;
        try
        {
            createdBackup = backend.SaveTrustedHardeningBackupIfAbsent(
                new HardeningBackupRecord(id, HardeningScope.Machine, hadPrior, priorValue, clock.GetUtcNow()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(HelperStatus.Failed, "Could not save admin-trusted hardening backup.");
        }

        var target = HardeningCatalog.TargetDwordFor(id);
        var ok = backend.TryWriteMachineHardening(id, target, out var errorCode);
        var readOk = backend.TryReadMachineHardeningState(id, out var afterHad, out var afterValue, out _, out _, out var afterTamper);
        if (readOk && afterHad && afterValue == target)
        {
            return new(HelperStatus.Succeeded, TamperProtected: afterTamper);
        }

        if (createdBackup && readOk && afterHad == hadPrior && (!hadPrior || afterValue == priorValue))
        {
            TryDeleteTrustedHardeningBackup(id);
        }

        if (def.UsesDefender && (tamper == true || afterTamper == true))
        {
            return new(HelperStatus.TamperProtected, ok ? "Read-back unchanged under Tamper Protection." : $"Error {errorCode}", TamperProtected: true);
        }

        return new(HelperStatus.VerifyFailed, ok ? "Hardening read-back mismatch." : $"Error {errorCode}", TamperProtected: afterTamper);
    }

    private HelperResponse HandleRestoreHardening(string id)
    {
        var def = HardeningCatalog.Find(id);
        if (def is null || !HardeningCatalog.IsMachineHelperItem(id))
        {
            return new(HelperStatus.Rejected, "Invalid machine hardening item.");
        }

        var backup = backend.LoadTrustedHardeningBackup(id);
        if (backup is null || backup.Scope != HardeningScope.Machine || !string.Equals(backup.Id, id, StringComparison.Ordinal))
        {
            return new(HelperStatus.Rejected, "No admin-trusted hardening backup exists.");
        }

        if (!backend.TryReadMachineHardeningState(id, out var currentHad, out var currentValue, out var defenderActive, out var thirdPartyAv, out var tamper))
        {
            return new(HelperStatus.Failed, "Could not read current hardening state.");
        }

        if (def.UsesDefender)
        {
            if (thirdPartyAv) return new(HelperStatus.ThirdPartyAntivirusActive, TamperProtected: tamper);
            if (!defenderActive) return new(HelperStatus.DefenderInactive, TamperProtected: tamper);
        }

        if (currentHad == backup.HadPriorValue && (!backup.HadPriorValue || currentValue == backup.PriorDwordValue))
        {
            TryDeleteTrustedHardeningBackup(id);
            return new(HelperStatus.AlreadyInState, TamperProtected: tamper);
        }

        int? restoreVal = backup.HadPriorValue ? backup.PriorDwordValue : null;
        var ok = backend.TryWriteMachineHardening(id, restoreVal, out var errorCode);
        var readOk = backend.TryReadMachineHardeningState(id, out var afterHad, out var afterValue, out _, out _, out var afterTamper);
        if (readOk && afterHad == backup.HadPriorValue && (!backup.HadPriorValue || afterValue == backup.PriorDwordValue))
        {
            TryDeleteTrustedHardeningBackup(id);
            return new(HelperStatus.Succeeded, TamperProtected: afterTamper);
        }

        if (def.UsesDefender && (tamper == true || afterTamper == true))
        {
            return new(HelperStatus.TamperProtected, ok ? "Read-back unchanged under Tamper Protection." : $"Error {errorCode}", TamperProtected: true);
        }

        return new(HelperStatus.VerifyFailed, ok ? "Hardening restore read-back mismatch." : $"Error {errorCode}", TamperProtected: afterTamper);
    }

    private HelperResponse HandleMachineContextMenu(HelperRequest request, bool disable)
    {
        var subKey = request.RegistrySubKey!;
        var id = request.ContextMenuId!;
        if (!backend.TryReadMachineContextMenu(subKey, out var verb, out var display, out var command, out var hadLegacy, out var kind, out var base64))
        {
            return new(HelperStatus.NotFound, "Context-menu entry was not found.");
        }

        if (ContextMenuPolicy.IsProtected(verb, display, command))
        {
            return new(HelperStatus.Protected, "Protected context-menu entry cannot be modified.");
        }

        if (disable)
        {
            if (hadLegacy)
            {
                return new(HelperStatus.AlreadyInState);
            }

            bool createdBackup;
            try
            {
                createdBackup = backend.SaveTrustedContextMenuBackupIfAbsent(new ContextMenuBackupRecord(
                    id, display, ContextMenuScope.Machine, subKey, hadLegacy, kind, base64, clock.GetUtcNow()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(HelperStatus.Failed, "Could not save admin-trusted context-menu backup.");
            }

            try
            {
                backend.WriteMachineContextMenuLegacyDisable(subKey, setEmpty: true);
            }
            catch
            {
                if (createdBackup
                    && backend.TryReadMachineContextMenu(subKey, out _, out _, out _, out var checkHad, out _, out _)
                    && !checkHad)
                {
                    TryDeleteTrustedContextMenuBackup(id);
                }

                throw;
            }

            if (!backend.TryReadMachineContextMenu(subKey, out _, out _, out _, out var afterHad, out _, out _) || !afterHad)
            {
                if (createdBackup
                    && backend.TryReadMachineContextMenu(subKey, out _, out _, out _, out var confirmHad, out _, out _)
                    && !confirmHad)
                {
                    TryDeleteTrustedContextMenuBackup(id);
                }

                return new(HelperStatus.VerifyFailed, "Context-menu disable read-back mismatch.");
            }

            return new(HelperStatus.Succeeded);
        }

        var backup = backend.LoadTrustedContextMenuBackup(id);
        var expectPresent = backup?.PriorHadLegacyDisable ?? false;
        if (hadLegacy == expectPresent)
        {
            TryDeleteTrustedContextMenuBackup(id);
            return new(HelperStatus.AlreadyInState);
        }

        if (backup is { PriorHadLegacyDisable: true })
        {
            if (string.IsNullOrEmpty(backup.PriorValueKind) || backup.PriorValueBase64 is null)
            {
                return new(HelperStatus.Failed, "Trusted context-menu backup is missing original value metadata.");
            }

            backend.WriteMachineContextMenuLegacyDisable(subKey, setEmpty: false, backup.PriorValueKind, backup.PriorValueBase64);
            if (!backend.TryReadMachineContextMenu(subKey, out _, out _, out _, out var restoredHad, out var restoredKind, out var restoredBase64)
                || !restoredHad
                || !string.Equals(restoredKind, backup.PriorValueKind, StringComparison.Ordinal)
                || !string.Equals(restoredBase64, backup.PriorValueBase64, StringComparison.Ordinal))
            {
                return new(HelperStatus.VerifyFailed, "Context-menu enable read-back mismatch.");
            }
        }
        else
        {
            backend.WriteMachineContextMenuLegacyDisable(subKey, setEmpty: false);
            if (!backend.TryReadMachineContextMenu(subKey, out _, out _, out _, out var restoredHad, out _, out _)
                || restoredHad)
            {
                return new(HelperStatus.VerifyFailed, "Context-menu enable read-back mismatch.");
            }
        }

        TryDeleteTrustedContextMenuBackup(id);
        return new(HelperStatus.Succeeded);
    }

    private HelperResponse HandleReadStorageReliability()
    {
        var items = backend.ReadStorageReliability()
            .Where(static r => r is not null && !string.IsNullOrWhiteSpace(r.DeviceId))
            .Take(HardwarePolicy.MaxStorageReliabilityEntries)
            .ToList();
        return new(HelperStatus.Succeeded, StorageReliability: items);
    }

    private HelperResponse HandleCleanSystemCache(SystemCacheTargetId target, CancellationToken cancel)
    {
        if (!SystemCachePolicy.IsValidTarget(target))
        {
            return new(HelperStatus.Rejected, "Invalid system cache target.");
        }

        var result = backend.CleanSystemCache(target, cancel);
        return new(result.Status, result.Detail, SystemCacheResult: result);
    }

    private HelperResponse HandleThirdPartyService(string serviceName, bool restore)
    {
        if (!ThirdPartyServicePolicy.IsValidServiceName(serviceName))
        {
            return new(HelperStatus.Rejected, "Invalid service name.");
        }

        if (ThirdPartyServicePolicy.IsProtectedService(serviceName, binaryPath: "", isMicrosoftSigned: false, out var protReason))
        {
            return new(HelperStatus.Protected, protReason);
        }

        var result = restore
            ? backend.RestoreThirdPartyService(serviceName)
            : backend.DisableThirdPartyService(serviceName);
        if (result.Succeeded)
        {
            return new(HelperStatus.Succeeded, result.Detail);
        }

        var status = result.Detail is not null && result.Detail.Contains("protected", StringComparison.OrdinalIgnoreCase)
            ? HelperStatus.Protected
            : HelperStatus.Failed;
        return new(status, result.Detail);
    }

    private HelperResponse HandleRunRepairAction(RepairActionId actionId, CancellationToken cancel)
    {
        if (!RepairBoxCatalog.IsValidAction(actionId))
        {
            return new(HelperStatus.Rejected, "Invalid repair action.");
        }

        var result = backend.RunRepairAction(actionId, cancel);
        // Bound OutputTail inside the IPC frame limit even when CJK characters take 3 bytes in UTF-8.
        var safeTail = RepairBoxCatalog.BuildOutputTail(result.OutputTail, 1500);
        var boundedResult = result.OutputTail.Length > safeTail.Length
            ? result with { OutputTail = safeTail }
            : result;
        var status = boundedResult.Status switch
        {
            RepairExecutionStatus.Succeeded or RepairExecutionStatus.RebootRequired => HelperStatus.Succeeded,
            RepairExecutionStatus.Rejected => HelperStatus.Rejected,
            RepairExecutionStatus.Cancelled => HelperStatus.Cancelled,
            _ => HelperStatus.Failed,
        };
        return new(status, boundedResult.Summary, RepairResult: boundedResult);
    }

    private HelperResponse HandleApplyMachineEnvPath(string envPathValue, string? expectedOriginalHash)
    {
        var (status, result, backupId) = backend.ApplyMachineEnvPath(envPathValue, expectedOriginalHash);
        return new(status, result.Error, EnvPathResult: result, BackupId: backupId);
    }

    private HelperResponse HandleRestoreMachineEnvPath(string backupId)
    {
        var (status, result) = backend.RestoreMachineEnvPath(backupId);
        return new(status, result.Error, EnvPathResult: result, BackupId: backupId);
    }

    private HelperResponse HandleSaveHostsFile(string content, bool allowCriticalDomains)
    {
        var (status, result) = backend.SaveHostsFile(content, allowCriticalDomains);
        return new(status, result.Error, HostsResult: result, BackupId: result.BackupSnapshot?.SnapshotId);
    }

    private HelperResponse HandleRestoreHostsSnapshot(string snapshotId, bool allowCriticalDomains)
    {
        var (status, result) = backend.RestoreHostsSnapshot(snapshotId, allowCriticalDomains);
        return new(status, result.Error, HostsResult: result, BackupId: result.BackupSnapshot?.SnapshotId);
    }

    private HelperResponse HandleApplyDefenderPolicy(HelperRequest request, CancellationToken cancel)
    {
        var result = backend.ApplyDefenderPolicy(
            request.DefenderAction!.Value,
            request.DefenderTarget,
            request.DefenderModeValue,
            request.DefenderExclusionKind,
            request.BackupId,
            cancel);

        var status = result.Status switch
        {
            DefenderPolicyChangeStatus.Applied or DefenderPolicyChangeStatus.Restored => HelperStatus.Succeeded,
            DefenderPolicyChangeStatus.AlreadyInState => HelperStatus.AlreadyInState,
            DefenderPolicyChangeStatus.InvalidInput => HelperStatus.Rejected,
            DefenderPolicyChangeStatus.AccessDenied => HelperStatus.AccessDenied,
            DefenderPolicyChangeStatus.TamperProtected => HelperStatus.TamperProtected,
            DefenderPolicyChangeStatus.VerifyFailed => HelperStatus.VerifyFailed,
            DefenderPolicyChangeStatus.Unavailable => HelperStatus.NotInstalled,
            _ => HelperStatus.Failed,
        };

        var backupId = string.IsNullOrWhiteSpace(result.BackupPath) ? null : Path.GetFileName(result.BackupPath);
        return new(status, result.ErrorMessage, DefenderPolicyResult: result, BackupId: backupId);
    }

    private void TryDeleteTrustedHardeningBackup(string id)
    {
        try { backend.DeleteTrustedHardeningBackup(id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void TryDeleteTrustedContextMenuBackup(string id)
    {
        try { backend.DeleteTrustedContextMenuBackup(id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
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

    private void TryDeleteTrustedLeftoverBackup(string leftoverId)
    {
        try
        {
            backend.DeleteTrustedLeftoverBackup(leftoverId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void TryDeleteTrustedStartupBackup(string entryId)
    {
        try
        {
            backend.DeleteTrustedStartupBackup(entryId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public static class HelperPipeProtocol
{
    public const int MaxMessageBytes = 256 * 1024;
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

    public static async Task<byte[]> ReadFramedAsync(Stream stream, CancellationToken cancel = default)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancel).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxMessageBytes)
        {
            throw new IOException("Helper IPC frame length is invalid.");
        }

        var buffer = new byte[length];
        await stream.ReadExactlyAsync(buffer, cancel).ConfigureAwait(false);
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
