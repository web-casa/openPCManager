using System.Diagnostics;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Space;

/// <summary>
/// Streaming, budgeted, deterministic storage scanner that deduplicates hardlinks globally
/// across all apps via <see cref="FileIdentity"/> (with normalized path fallback when identity
/// cannot be read) and credits cross-app shared bytes truthfully to every referencing app
/// while counting each physical file strictly once in snapshot totals.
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

    private sealed record FileFact(FileIdentity Id, string FallbackKey, long Bytes, AppStorageBucketKind Bucket);

    private sealed record ClaimScanOutput(
        DirectoryClaim Claim,
        bool CanonicalOk,
        bool AccessDenied,
        bool Truncated,
        List<FileFact> FileFacts);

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

        // Build deterministic owner map keyed by FileIdentity (or fallback path+size when identity unavailable).
        var identityOwners = new Dictionary<FileIdentity, HashSet<string>>();
        var fallbackOwners = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var outItem in outputs)
        {
            foreach (var fact in outItem.FileFacts)
            {
                if (fact.Id != default)
                {
                    if (!identityOwners.TryGetValue(fact.Id, out var owners))
                    {
                        owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        identityOwners[fact.Id] = owners;
                    }

                    owners.Add(outItem.Claim.AppInstanceKey);
                }
                else
                {
                    if (!fallbackOwners.TryGetValue(fact.FallbackKey, out var owners))
                    {
                        owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        fallbackOwners[fact.FallbackKey] = owners;
                    }

                    owners.Add(outItem.Claim.AppInstanceKey);
                }
            }
        }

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

        var globalUniqueIdentities = new HashSet<FileIdentity>();
        var globalUniqueFallbacks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<AppStorageEntry>(plan.Apps.Count);
        long totalInstallMeasured = 0, totalRegistryEstimated = 0, totalCache = 0, totalUserData = 0, totalSharedUnique = 0;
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
            var appSeenIdentities = new HashSet<FileIdentity>();
            var appSeenFallbacks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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

                long claimInstall = 0, claimCache = 0, claimUserData = 0, claimShared = 0;
                int claimFiles = 0;
                foreach (var fact in item.FileFacts)
                {
                    var hasId = fact.Id != default;
                    var isNewForApp = hasId ? appSeenIdentities.Add(fact.Id) : appSeenFallbacks.Add(fact.FallbackKey);
                    var isNewGlobal = hasId ? globalUniqueIdentities.Add(fact.Id) : globalUniqueFallbacks.Add(fact.FallbackKey);
                    var isShared = hasId
                        ? identityOwners.TryGetValue(fact.Id, out var owners) && owners.Count > 1
                        : fallbackOwners.TryGetValue(fact.FallbackKey, out var fbOwners) && fbOwners.Count > 1;

                    if (isShared)
                    {
                        // Credit shared dependency bytes to every referencing app (deduped per app),
                        // while counting globally ONLY once in snapshot totals!
                        if (isNewForApp)
                        {
                            claimShared += fact.Bytes;
                            claimFiles++;
                        }

                        if (isNewGlobal)
                        {
                            totalSharedUnique += fact.Bytes;
                        }

                        continue;
                    }

                    if (!isNewGlobal)
                    {
                        continue;
                    }

                    claimFiles++;
                    switch (fact.Bucket)
                    {
                        case AppStorageBucketKind.InstallBinary:
                            claimInstall += fact.Bytes;
                            break;
                        case AppStorageBucketKind.Cache:
                            claimCache += fact.Bytes;
                            break;
                        default:
                            claimUserData += fact.Bytes;
                            break;
                    }
                }

                if (item.Claim.DefaultBucket == AppStorageBucketKind.InstallBinary && item.CanonicalOk && !item.AccessDenied)
                {
                    hasInstallMeasured = true;
                }

                appInstall += claimInstall;
                appCache += claimCache;
                appUserData += claimUserData;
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

                locations.Add(new AppStorageLocation(
                    Path: item.Claim.Path,
                    Bucket: item.Claim.DefaultBucket,
                    Bytes: claimInstall + claimCache + claimUserData + claimShared,
                    FileCount: claimFiles,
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

        var totalMeasured = totalInstallMeasured + totalCache + totalUserData + totalSharedUnique;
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
            TotalSharedBytes: totalSharedUnique,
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
        var facts = new List<FileFact>();
        if (!_fs.IsAllowedLocalVolume(claim.Path) || !_fs.TryCanonicalizeSafeDirectory(claim.Path, out var canonicalRoot))
        {
            return new ClaimScanOutput(claim, false, true, false, facts);
        }

        var stack = new Stack<(string Dir, int Depth, string RelPath)>();
        stack.Push((canonicalRoot, 0, ""));
        var rootFiles = 0;
        var truncated = false;
        var accessDenied = false;

        while (stack.Count > 0 && !truncated)
        {
            cancel.ThrowIfCancellationRequested();
            if (Volatile.Read(ref globalDirs) >= _budget.MaxTotalDirectories
                || Volatile.Read(ref globalFiles) >= _budget.MaxTotalFiles
                || rootFiles >= _budget.MaxFilesPerRoot)
            {
                if (Volatile.Read(ref globalDirs) >= _budget.MaxTotalDirectories
                    || Volatile.Read(ref globalFiles) >= _budget.MaxTotalFiles)
                {
                    Interlocked.Exchange(ref globalBudgetHit, 1);
                }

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
            var remaining = Math.Min(_budget.MaxFilesPerRoot - rootFiles, _budget.MaxTotalFiles - Volatile.Read(ref globalFiles));
            if (remaining <= 0)
            {
                truncated = true;
                break;
            }

            // Allow extra headroom for directory entries while still capping runaway directories early.
            var entryBudget = Math.Min(remaining + 2048, 25_000);
            DirEnumerationResult dirResult;
            try
            {
                dirResult = _fs.EnumerateChildrenSafe(currentDir, entryBudget, cancel);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                accessDenied = true;
                continue;
            }

            if (dirResult.AccessDenied)
            {
                accessDenied = true;
                continue;
            }

            if (dirResult.Truncated)
            {
                truncated = true;
            }

            foreach (var entry in dirResult.Entries)
            {
                cancel.ThrowIfCancellationRequested();
                if (entry.IsReparsePoint || entry.IsCloudPlaceholder)
                {
                    continue;
                }

                if (entry.IsDirectory)
                {
                    var normChild = AppStoragePathPolicy.NormalizePath(entry.FullPath);
                    if (claim.ExcludedSubPaths.Any(ex =>
                        string.Equals(normChild, ex, StringComparison.OrdinalIgnoreCase)
                        || AppStoragePathPolicy.IsStrictChildOf(normChild, ex)))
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
                    var bytes = Math.Max(0, entry.Bytes);
                    var fallbackKey = $"{AppStoragePathPolicy.NormalizePath(entry.FullPath)}|{bytes}";
                    facts.Add(new FileFact(entry.Identity, fallbackKey, bytes, bucket));
                }
            }
        }

        return new ClaimScanOutput(claim, true, accessDenied, truncated, facts);
    }
}
