namespace OpenPCManager.Core.SystemClean;

public sealed record WindowsOldEstimate(
    bool Exists,
    string Path,
    long EstimatedBytes,
    int EstimatedFiles,
    bool Truncated,
    int SkippedEntries,
    DateTimeOffset? LastWriteUtc = null);

public sealed record RecycleBinEstimate(
    string DriveRoot,
    long SizeBytes,
    long ItemCount,
    bool Available,
    string? Error = null);

public sealed record DriverStorePackageInfo(
    string PublishedName,
    string OriginalName,
    string ProviderName,
    string ClassName,
    string DriverVersion,
    string SignerName,
    string? ClassGuid = null);

public sealed record DriverStoreEstimate(
    IReadOnlyList<DriverStorePackageInfo> Packages,
    bool Succeeded,
    string? Error = null);

public sealed record ExtendedSystemEstimate(
    DateTimeOffset CapturedAt,
    WindowsOldEstimate WindowsOld,
    IReadOnlyList<RecycleBinEstimate> RecycleBins,
    DriverStoreEstimate DriverStore);

/// <summary>
/// Strictly read-only estimator for <c>Windows.old</c>, per-drive Recycle Bin usage, and
/// third-party driver store packages.
/// </summary>
public interface IExtendedSystemEstimator
{
    WindowsOldEstimate EstimateWindowsOld(
        string? windowsOldPath = null,
        int maxEntries = 50_000,
        int maxDepth = 16,
        CancellationToken cancel = default);

    IReadOnlyList<RecycleBinEstimate> EstimateRecycleBins(CancellationToken cancel = default);

    Task<DriverStoreEstimate> EnumerateDriverStoreAsync(CancellationToken cancel = default);

    Task<ExtendedSystemEstimate> ReadEstimateAsync(CancellationToken cancel = default);
}
