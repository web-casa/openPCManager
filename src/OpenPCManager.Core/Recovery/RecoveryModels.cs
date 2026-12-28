namespace OpenPCManager.Core.Recovery;

/// <summary>
/// High-level filter categories for the Unified Recovery Center.
/// </summary>
public enum RecoveryCategory
{
    All,
    Quarantine,
    SystemSettings,
    CleanupLog,
}

/// <summary>
/// Underlying local backup or log source backing a recovery entry.
/// </summary>
public enum RecoverySourceKind
{
    Quarantine,
    EnvPathUser,
    EnvPathMachine,
    HostsSnapshot,
    NetworkProxy,
    StartupBackup,
    LeftoverBackup,
    ContextMenuBackup,
    HardeningBackup,
    ServiceBackup,
    OperationLog,
}

/// <summary>
/// Honest recovery capability surfaced to the user before they click any action.
/// </summary>
public enum RecoveryCapability
{
    /// <summary>Can be restored straight from the Recovery Center through the unified approval gate.</summary>
    DirectRestore,

    /// <summary>Opens the dedicated management view where per-item restore controls live.</summary>
    ManageInPage,

    /// <summary>Requires the installed edition with the elevated Helper component.</summary>
    InstalledOnly,

    /// <summary>Files were moved to the Windows Recycle Bin and can be recovered there.</summary>
    RecycleBinOnly,

    /// <summary>Action cannot be reversed (e.g. direct cache deletion or DISM component cleanup).</summary>
    Irreversible,
}

/// <summary>
/// Unified view model record representing a single recoverable backup, quarantine item,
/// or historical operation across all openPCManager modules.
/// </summary>
public sealed record RecoveryCenterItem(
    string Id,
    RecoverySourceKind Source,
    RecoveryCategory Category,
    DateTimeOffset TimestampUtc,
    string Title,
    string Detail,
    RecoveryCapability Capability,
    string? TargetKey = null,
    string? ExpiryText = null,
    long Bytes = 0)
{
    public bool IsReversible =>
        Capability is RecoveryCapability.DirectRestore
            or RecoveryCapability.ManageInPage
            or RecoveryCapability.RecycleBinOnly;
}
