using System.Diagnostics;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Space;

/// <summary>
/// Streaming, budgeted, deterministic storage scanner that deduplicates hardlinks globally
/// across all apps via <see cref="FileIdentity"/> and tracks cross-app shared bytes separately.
/// Never follows reparse points or hydrates cloud placeholders.
/// </summary>
public sealed class BoundedStorageScanner
{
    private readonly IStorageFileSystem _fs;
    private readonly AppStorageScanBudget _budget;
    private readonly TimeProvider _clock;

    public BoundedStorageScanner(
        IStorageFileSystem fs,
        AppStorageScanBudget? budget = null,
        TimeProvider? clock = null)
    {
        _fs = fs;
        _budget = budget ?? new AppStorageScanBudget();
        _clock = clock ?? TimeProvider.System;
    }

    private sealed record ClaimScanOutput(
        DirectoryClaim Claim,
        bool CanonicalOk,
        bool AccessDenied,
        bool Truncated,
        long InstallBytes,
        long CacheBytes,
        long UserDataBytes,
        int InstallFiles,
        int CacheFiles,
        int UserDataFiles,
        List<(FileIdentity Id, long Bytes, AppStorageBucketKind Bucket)> FileFacts);

    public AppStorageSnapshot Scan(
        AppCorrelationPlan plan,
        IProgress<(int Done, int Total, string CurrentApp)>? progress = null,
        CancellationToken cancel = default)
    {
        var globalFiles = 0;
        var globalDirs = 0;
        var globalBudgetHit = 0;
        var doneCount = 0;
        var totalClaims = plan.Claims.Count;
        var appNameByKey = plan.Apps.ToDictionary(a => a.InstanceKey, a => a.Name, StringComparer.OrdinalIgnoreCase);
        var lastReportMs = 0L;
        var sw = Stopwatch.StartNew();

        // Parallel scan produces isolated per-claim outputs; merge happens deterministically afterwards!
        var outputs = new ClaimScanOutput[totalClaims];
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(_budget.MaxConcurrency, 1, 4),
            CancellationToken = cancel,
        };

        Parallel.For(0, totalClaims, options, idx =>
        {
            var claim = plan.Claims[idx];
            outputs[idx] = ScanSingleClaim(claim, ref globalFiles, ref globalDirs, ref globalBudgetHit, cancel);

            var done = Interlocked.Increment(ref doneCount);
            if (progress is not null)
            {
                var elapsedMs = sw.ElapsedMilliseconds;
                var prev = Interlocked.Read(ref lastReportMs);
                if (done == totalClaims || elapsedMs - prev >= 250)
                {
                    if (Interlocked.CompareExchange(ref lastReportMs, elapsedMs, prev) == prev || done == totalClaims)
                    {
                        var label = appNameByKey.GetValueOrDefault(claim.AppInstanceKey, "");
                        progress.Report((done, totalClaims, label));
                    }
                }
            }
        });

        // Deterministic global hardlink dedup & cross-app shared attribution
        var identityOwners = new Dictionary<FileIdentity, HashSet<string>>();
        var identityBytes = new Dictionary<FileIdentity, long>();
        foreach (var outItem in outputs)
        {
            foreach (var (fid, bytes, _) in outItem.FileFacts)
            {
                if (fid == default)
                {
                    continue;
                }

                if (!identityOwners.TryGetValue(fid, out var owners))
                {
                    owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    identityOwners[fid] = owners;
                    identityBytes[fid] = bytes;
                }

                owners.Add(outItem.Claim.AppInstanceKey);
            }
        }

        // Map claims back to apps cleanly
        var byApp = new Dictionary<string, List<ClaimScanOutput>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in outputs)
        {
            if (!byApp.TryGetValue(item.Claim.AppInstanceKey, out var list))
            {
                list = [];
                byApp[item.Claim.AppInstanceKey] = list;
            }

            list.Add(item);
        }

        var globalUniqueCounted = new HashSet<FileIdentity>();
        var entries = new List<AppStorageEntry>(plan.Apps.Count);
        long totalInstallMeasured = 0, totalRegistryEstimated = 0, totalCache = 0, totalUserData = 0, totalShared = 0;
        var matchedApps = 0;
        var unknownInstall = 0;
        var anyPartial = Volatile.Read(ref globalBudgetHit) != 0;

        foreach (var app in plan.Apps.OrderBy(a => a.InstanceKey, StringComparer.OrdinalIgnoreCase))
        {
            var regEst = app.RegistryEstimatedBytes is > 0 ? app.RegistryEstimatedBytes : null;
            if (regEst is { } est)
            {
                totalRegistryEstimated += est;
            }

            if (!byApp.TryGetValue(app.InstanceKey, out var appOutputs) || appOutputs.Count == 0)
            {
                var installMeas = regEst is { } re
                    ? new StorageMeasurement(re, SizeMeasurementKind.RegistryEstimate)
                    : new StorageMeasurement(null, SizeMeasurementKind.Unknown);
                if (installMeas.Kind == SizeMeasurementKind.Unknown)
                {
                    unknownInstall++;
                }

                entries.Add(new AppStorageEntry(
                    InstanceKey: app.InstanceKey,
                    Name: app.Name,
                    Publisher: app.Publisher,
                    Version: app.Version,
                    Kind: app.Kind,
                    Install: installMeas,
                    CacheBytes: 0,
                    UserDataBytes: 0,
                    SharedBytes: 0,
                    MeasuredTotalBytes: 0,
                    RegistryEstimatedBytes: regEst,
                    Ownership: OwnershipConfidence.Ambiguous,
                    Coverage: ScanCoverage.Unreadable,
                    Locations: [],
                    IconLocation: app.IconLocation,
                    PackageFullName: app.PackageFullName));
                continue;
            }

            matchedApps++;
            long appInstall = 0, appCache = 0, appUserData = 0, appShared = 0;
            var hasInstallMeasured = false;
            var hasUnreadable = false;
            var hasTruncated = false;
            var bestOwnership = OwnershipConfidence.Ambiguous;
            var locations = new List<AppStorageLocation>();

            foreach (var item in appOutputs)
            {
                if (!item.CanonicalOk || item.AccessDenied)
                {
                    hasUnreadable = true;
                }

                if (item.Truncated)
                {
                    hasTruncated = true;
                    anyPartial = true;
                }

                if (item.Claim.Ownership < bestOwnership)
                {
                    bestOwnership = item.Claim.Ownership;
                }

                long claimUniqueInstall = 0, claimUniqueCache = 0, claimUniqueUserData = 0, claimShared = 0;
                int fInstall = 0, fCache = 0, fUser = 0;
                foreach (var (fid, bytes, bucket) in item.FileFacts)
                {
                    var isCrossAppShared = fid != default && identityOwners.TryGetValue(fid, out var owners) && owners.Count > 1;
                    if (fid != default && !globalUniqueCounted.Add(fid))
                    {
                        continue;
                    }

                    if (isCrossAppShared)
                    {
                        claimShared += bytes;
                        continue;
                    }

                    switch (bucket)
                    {
                        case AppStorageBucketKind.InstallBinary:
                            claimUniqueInstall += bytes;
                            fInstall++;
                            break;
                        case AppStorageBucketKind.Cache:
                            claimUniqueCache += bytes;
                            fCache++;
                            break;
                        default:
                            claimUniqueUserData += bytes;
                            fUser++;
                            break;
                    }
                }

                if (item.Claim.DefaultBucket == AppStorageBucketKind.InstallBinary && item.CanonicalOk && !item.AccessDenied)
                {
                    hasInstallMeasured = true;
                }

                appInstall += claimUniqueInstall;
                appCache += claimUniqueCache;
                appUserData += claimUniqueUserData;
                appShared += claimShared;

                var coverage = !item.CanonicalOk || item.AccessDenied
                    ? ScanCoverage.Unreadable
                    : item.Truncated
                        ? ScanCoverage.Partial
                        : ScanCoverage.Complete;

                var locMeasKind = coverage == ScanCoverage.Unreadable
                    ? SizeMeasurementKind.Unknown
                    : coverage == ScanCoverage.Partial
                        ? SizeMeasurementKind.Partial
                        : SizeMeasurementKind.Measured;

                var claimTotalBytes = claimUniqueInstall + claimUniqueCache + claimUniqueUserData + claimShared;
                var claimTotalFiles = fInstall + fCache + fUser;
                locations.Add(new AppStorageLocation(
                    Path: item.Claim.Path,
                    Bucket: item.Claim.DefaultBucket,
                    Bytes: claimTotalBytes,
                    FileCount: claimTotalFiles,
                    Ownership: item.Claim.Ownership,
                    Measurement: locMeasKind,
                    Coverage: coverage,
                    BasisKey: item.Claim.BasisKey));
            }

            StorageMeasurement finalInstall;
            if (hasInstallMeasured)
            {
                finalInstall = new StorageMeasurement(
                    appInstall,
                    hasTruncated ? SizeMeasurementKind.Partial : SizeMeasurementKind.Measured);
                totalInstallMeasured += appInstall;
            }
            else if (regEst is { } re)
            {
                finalInstall = new StorageMeasurement(re, SizeMeasurementKind.RegistryEstimate);
            }
            else
            {
                finalInstall = new StorageMeasurement(null, SizeMeasurementKind.Unknown);
                unknownInstall++;
            }

            var installForInvariant = finalInstall.Kind is SizeMeasurementKind.Measured or SizeMeasurementKind.Partial
                ? finalInstall.Bytes ?? 0
                : 0;
            var measuredTotal = installForInvariant + appCache + appUserData + appShared;

            totalCache += appCache;
            totalUserData += appUserData;
            totalShared += appShared;

            var entryCoverage = hasTruncated
                ? ScanCoverage.Partial
                : hasUnreadable
                    ? (locations.Any(l => l.Coverage == ScanCoverage.Complete) ? ScanCoverage.Partial : ScanCoverage.Unreadable)
                    : ScanCoverage.Complete;

            entries.Add(new AppStorageEntry(
                InstanceKey: app.InstanceKey,
                Name: app.Name,
                Publisher: app.Publisher,
                Version: app.Version,
                Kind: app.Kind,
                Install: finalInstall,
                CacheBytes: appCache,
                UserDataBytes: appUserData,
                SharedBytes: appShared,
                MeasuredTotalBytes: measuredTotal,
                RegistryEstimatedBytes: regEst,
                Ownership: bestOwnership,
                Coverage: entryCoverage,
                Locations: locations,
                IconLocation: app.IconLocation,
                PackageFullName: app.PackageFullName));
        }

        var sorted = entries
            .OrderByDescending(e => e.MeasuredTotalBytes)
            .ThenByDescending(e => e.RegistryEstimatedBytes ?? 0)
            .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var totalMeasured = totalInstallMeasured + totalCache + totalUserData + totalShared;
        string? truncReason = Volatile.Read(ref globalBudgetHit) != 0
            ? "Global scan budget reached"
            : anyPartial
                ? "Some directories reached scan limit or were unreadable"
                : null;

        return new AppStorageSnapshot(
            CapturedAtUtc: _clock.GetUtcNow(),
            Apps: sorted,
            TotalAppCount: plan.Apps.Count,
            MatchedAppCount: matchedApps,
            UnknownInstallCount: unknownInstall,
            TotalInstallMeasuredBytes: totalInstallMeasured,
            TotalRegistryEstimatedBytes: totalRegistryEstimated,
            TotalCacheBytes: totalCache,
            TotalUserDataBytes: totalUserData,
            TotalSharedBytes: totalShared,
            TotalMeasuredBytes: totalMeasured,
            Partial: anyPartial,
            TruncationReason: truncReason);
    }

    private ClaimScanOutput ScanSingleClaim(
        DirectoryClaim claim,
        ref int globalFiles,
        ref int globalDirs,
        ref int globalBudgetHit,
        CancellationToken cancel)
    {
        var facts = new List<(FileIdentity, long, AppStorageBucketKind)>();
        if (!_fs.IsAllowedLocalVolume(claim.Path) || !_fs.TryCanonicalizeSafeDirectory(claim.Path, out var canonicalRoot))
        {
            return new ClaimScanOutput(claim, false, true, false, 0, 0, 0, 0, 0, 0, facts);
        }

        var stack = new Stack<(string Dir, int Depth, string RelPath)>();
        stack.Push((canonicalRoot, 0, ""));
        var rootFiles = 0;
        var truncated = false;
        var accessDenied = false;

        while (stack.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            if (Volatile.Read(ref globalDirs) >= _budget.MaxTotalDirectories
                || Volatile.Read(ref globalFiles) >= _budget.MaxTotalFiles)
            {
                Interlocked.Exchange(ref globalBudgetHit, 1);
                truncated = true;
                break;
            }

            var (currentDir, depth, relPath) = stack.Pop();
            if (depth > _budget.MaxDepth)
            {
                truncated = true;
                continue;
            }

            Interlocked.Increment(ref globalDirs);
            var dirDenied = false;
            IEnumerable<SafeDirEntry> children;
            try
            {
                children = _fs.EnumerateChildrenSafe(currentDir, out dirDenied);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                accessDenied = true;
                continue;
            }

            if (dirDenied)
            {
                accessDenied = true;
                continue;
            }

            foreach (var entry in children)
            {
                cancel.ThrowIfCancellationRequested();
                if (entry.IsReparsePoint || entry.IsCloudPlaceholder)
                {
                    continue;
                }

                if (entry.IsDirectory)
                {
                    var normChild = AppStoragePathPolicy.NormalizePath(entry.FullPath);
                    if (claim.ExcludedSubPaths.Any(ex => string.Equals(normChild, ex, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    if (depth + 1 > _budget.MaxDepth)
                    {
                        truncated = true;
                        continue;
                    }

                    var childRel = string.IsNullOrEmpty(relPath) ? entry.Name : relPath + "\\" + entry.Name;
                    stack.Push((entry.FullPath, depth + 1, childRel));
                }
                else
                {
                    if (rootFiles >= _budget.MaxFilesPerRoot)
                    {
                        truncated = true;
                        break;
                    }

                    var gf = Interlocked.Increment(ref globalFiles);
                    if (gf > _budget.MaxTotalFiles)
                    {
                        Interlocked.Exchange(ref globalBudgetHit, 1);
                        truncated = true;
                        break;
                    }

                    rootFiles++;
                    var bucket = AppStorageCorrelator.ClassifyBucket(claim, relPath);
                    facts.Add((entry.Identity, Math.Max(0, entry.Bytes), bucket));
                }
            }
        }

        return new ClaimScanOutput(claim, true, accessDenied, truncated, 0, 0, 0, 0, 0, 0, facts);
    }
}
