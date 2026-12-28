using OpenPCManager.Core.Helper;

namespace OpenPCManager.Core.SystemClean;

public enum SystemCacheTargetId
{
    WindowsUpdateDownload = 1,
    DeliveryOptimization = 2,
    ComponentStoreCleanup = 3,
}

public sealed record SystemCacheItem(
    SystemCacheTargetId Id,
    string Key,
    long EstimatedBytes,
    int EstimatedFiles,
    bool RequiresElevation,
    bool SizeUnknown,
    string PathHint);

public sealed record SystemCacheSnapshot(
    DateTimeOffset CapturedAt,
    IReadOnlyList<SystemCacheItem> Items,
    bool CanExecuteElevated);

public sealed record SystemCacheCleanResult(
    SystemCacheTargetId Target,
    HelperStatus Status,
    long FreedBytes,
    int RemovedFiles,
    int SkippedFiles,
    string? Detail = null);

public interface ISystemCacheReader
{
    SystemCacheSnapshot ReadEstimate(bool canExecuteElevated);
}

public static class SystemCachePolicy
{
    public static bool IsValidTarget(SystemCacheTargetId target) => Enum.IsDefined(target);

    public static string KeyFor(SystemCacheTargetId target) => target switch
    {
        SystemCacheTargetId.WindowsUpdateDownload => "system.windows_update",
        SystemCacheTargetId.DeliveryOptimization => "system.delivery_optimization",
        SystemCacheTargetId.ComponentStoreCleanup => "system.dism_component_store",
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
    };
}
