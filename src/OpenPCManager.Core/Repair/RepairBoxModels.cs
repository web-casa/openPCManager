namespace OpenPCManager.Core.Repair;

/// <summary>
/// Strict allow-list of Windows repair box operations. No arbitrary commands or user-supplied arguments exist.
/// </summary>
public enum RepairActionId
{
    DismCheckHealth = 1,
    DismRestoreHealth = 2,
    SfcScanNow = 3,
    RebuildIconCache = 4,
    RebuildFontCache = 5,
    ResetPrintSpooler = 6,
    ResetWinsockIp = 7,
}

public sealed record RepairActionDescriptor(
    RepairActionId Id,
    string TitleKey,
    string DescriptionKey,
    string ImpactKey,
    bool RequiresElevation,
    bool RebootAdvised,
    int TimeoutSeconds);

public enum RepairExecutionStatus
{
    Succeeded,
    RebootRequired,
    Rejected,
    Cancelled,
    TimedOut,
    Failed,
}

public sealed record RepairExecutionResult(
    RepairActionId ActionId,
    RepairExecutionStatus Status,
    int ExitCode,
    string Summary,
    string OutputTail,
    bool RebootAdvised = false,
    string? Error = null);

public interface IRepairExecutor
{
    Task<RepairExecutionResult> ExecuteAsync(RepairActionId actionId, CancellationToken cancel = default);
}
