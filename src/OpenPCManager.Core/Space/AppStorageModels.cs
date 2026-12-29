using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Core.Space;

public enum SizeMeasurementKind
{
    Unknown,
    Measured,
    RegistryEstimate,
    Partial,
}

public enum OwnershipConfidence
{
    Verified,
    High,
    Ambiguous,
}

public enum ScanCoverage
{
    Complete,
    Partial,
    Unreadable,
}

public enum AppStorageBucketKind
{
    InstallBinary,
    Cache,
    UserData,
}

public sealed record StorageMeasurement(long? Bytes, SizeMeasurementKind Kind);

/// <summary>Lossless installed-app catalog record used exclusively for read-only storage correlation.</summary>
public sealed record AppCatalogItem(
    string InstanceKey,
    string DisplayGroupKey,
    string Name,
    string Publisher,
    string Version,
    AppInstallKind Kind,
    AppRegistryScope Scope,
    long? RegistryEstimatedBytes,
    string? InstallLocation,
    string? PackageFullName,
    string? PackageFamilyName,
    string? IconLocation,
    bool IsProtected);

public sealed record AppCatalogSnapshot(
    IReadOnlyList<AppCatalogItem> Items,
    int SkippedCount);

/// <summary>Global and per-root resource caps ensuring responsive scans even with 150+ installed apps.</summary>
public sealed record AppStorageScanBudget(
    int MaxTotalFiles = 600_000,
    int MaxTotalDirectories = 50_000,
    int MaxFilesPerRoot = 100_000,
    int MaxDepth = 20,
    int MaxConcurrency = 2);

public sealed record AppStorageLocation(
    string Path,
    AppStorageBucketKind Bucket,
    long Bytes,
    int FileCount,
    OwnershipConfidence Ownership,
    SizeMeasurementKind Measurement,
    ScanCoverage Coverage,
    string BasisKey);

/// <summary>
/// Storage breakdown for one installed app.
/// Invariant: <see cref="MeasuredTotalBytes"/> sums strictly measured unique bytes
/// (<c>InstallMeasured + CacheBytes + UserDataBytes + SharedBytes</c>); registry estimates stay separate.
/// </summary>
public sealed record AppStorageEntry(
    string InstanceKey,
    string Name,
    string Publisher,
    string Version,
    AppInstallKind Kind,
    StorageMeasurement Install,
    long CacheBytes,
    long UserDataBytes,
    long SharedBytes,
    long MeasuredTotalBytes,
    long? RegistryEstimatedBytes,
    OwnershipConfidence Ownership,
    ScanCoverage Coverage,
    IReadOnlyList<AppStorageLocation> Locations,
    string? IconLocation,
    string? PackageFullName);

public sealed record AppStorageSnapshot(
    DateTimeOffset CapturedAtUtc,
    IReadOnlyList<AppStorageEntry> Apps,
    int TotalAppCount,
    int MatchedAppCount,
    int UnknownInstallCount,
    long TotalInstallMeasuredBytes,
    long TotalRegistryEstimatedBytes,
    long TotalCacheBytes,
    long TotalUserDataBytes,
    long TotalSharedBytes,
    long TotalMeasuredBytes,
    bool Partial,
    string? TruncationReason = null,
    string? Warning = null);

public sealed record SafeDirEntry(
    string FullPath,
    string Name,
    bool IsDirectory,
    bool IsReparsePoint,
    bool IsCloudPlaceholder,
    long Bytes,
    FileIdentity Identity);

public sealed record DirEnumerationResult(
    IReadOnlyList<SafeDirEntry> Entries,
    bool AccessDenied,
    bool Truncated);

public interface IAppStorageCatalog
{
    Task<AppCatalogSnapshot> ReadAsync(CancellationToken cancel = default);
}

public interface IPackageIdentityResolver
{
    string? TryGetPackageFamilyName(string packageFullName);
}

/// <summary>Read-only bounded filesystem contract with strict fixed-volume, reparse-point, and cloud guards.</summary>
public interface IStorageFileSystem
{
    bool IsAllowedLocalVolume(string path);
    bool DirectoryExistsSafe(string path);
    bool TryCanonicalizeSafeDirectory(string path, out string canonical);
    DirEnumerationResult EnumerateChildrenSafe(string canonicalDir, int maxEntries, CancellationToken cancel);
}

public interface IAppStorageAnalyzer
{
    Task<AppStorageSnapshot> AnalyzeAsync(
        IProgress<(int Done, int Total, string CurrentApp)>? progress = null,
        CancellationToken cancel = default);
}
