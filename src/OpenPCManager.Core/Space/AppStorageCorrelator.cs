using System.Text.RegularExpressions;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Core.Space;

public enum AppDataFolderKind
{
    Generic,
    StorePackage,
    ChromiumUserData,
    FirefoxRoot,
}

public sealed record DirectoryClaim(
    string AppInstanceKey,
    string Path,
    AppStorageBucketKind DefaultBucket,
    AppDataFolderKind FolderKind,
    OwnershipConfidence Ownership,
    string BasisKey,
    int Priority,
    IReadOnlyList<string> ExcludedSubPaths);

public sealed record AppCorrelationPlan(
    IReadOnlyList<AppCatalogItem> Apps,
    IReadOnlyList<DirectoryClaim> Claims);

public sealed record AppStorageEnvironmentRoots(
    string LocalAppData,
    string AppData,
    string ProgramData);

/// <summary>
/// Builds a deterministic, non-overlapping directory claim plan across all installed apps
/// before any recursive scan runs. Strictly keeps pure-cache classification conservative.
/// </summary>
public static partial class AppStorageCorrelator
{
    private static readonly HashSet<string> StoreCacheTopFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "LocalCache", "TempState",
    };

    private static readonly HashSet<string> GenericCacheFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache", "Cache_Data", "Code Cache", "GPUCache",
        "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache",
        "ShaderCache", "GrShaderCache",
    };

    private static readonly HashSet<string> FirefoxCacheFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cache2", "startupCache", "jumpListCache",
    };

    private static readonly HashSet<string> GenericStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "apps", "bin", "core", "data", "desktop", "files", "game", "games", "home",
        "install", "installer", "local", "main", "microsoft", "program", "programs",
        "release", "runtime", "setup", "shared", "software", "system", "temp", "tool",
        "tools", "update", "updater", "utils", "windows", "x64", "x86", "arm64", "client",
    };

    private sealed record CuratedRule(
        string PublisherToken,
        string NameToken,
        string RootKind,
        string RelativePath,
        AppDataFolderKind FolderKind);

    private static readonly CuratedRule[] CuratedRules =
    [
        new("Google", "Chrome", "Local", @"Google\Chrome\User Data", AppDataFolderKind.ChromiumUserData),
        new("Microsoft", "Edge", "Local", @"Microsoft\Edge\User Data", AppDataFolderKind.ChromiumUserData),
        new("Brave", "Brave", "Local", @"BraveSoftware\Brave-Browser\User Data", AppDataFolderKind.ChromiumUserData),
        new("Mozilla", "Firefox", "Roaming", @"Mozilla\Firefox", AppDataFolderKind.FirefoxRoot),
        new("Mozilla", "Firefox", "Local", @"Mozilla\Firefox", AppDataFolderKind.FirefoxRoot),
        new("Microsoft", "Visual Studio Code", "Roaming", "Code", AppDataFolderKind.ChromiumUserData),
        new("Discord", "Discord", "Roaming", "discord", AppDataFolderKind.ChromiumUserData),
        new("Slack", "Slack", "Roaming", "Slack", AppDataFolderKind.ChromiumUserData),
        new("Telegram", "Telegram", "Roaming", "Telegram Desktop", AppDataFolderKind.Generic),
        new("Valve", "Steam", "Local", "Steam", AppDataFolderKind.Generic),
        new("Spotify", "Spotify", "Local", "Spotify", AppDataFolderKind.Generic),
    ];

    [GeneratedRegex(@"\s*(?:\(?\d+(?:\.\d+){1,3}\)?|\(?(?:x64|x86|64-bit|32-bit|arm64)\)?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingVersionOrArchRegex();

    public static AppCorrelationPlan BuildPlan(
        IReadOnlyList<AppCatalogItem> apps,
        AppStorageEnvironmentRoots roots,
        AppStoragePathPolicy policy,
        IStorageFileSystem fs)
    {
        var rawClaims = new List<DirectoryClaim>();
        var claimedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Priority 1: Store packages grouped by validated PackageFamilyName (claim Packages\<PFN> ONCE!)
        foreach (var app in apps.Where(a => a.Kind == AppInstallKind.Store).OrderBy(a => a.InstanceKey, StringComparer.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(app.PackageFamilyName) && !string.IsNullOrWhiteSpace(roots.LocalAppData))
            {
                var pfnDir = AppStoragePathPolicy.NormalizePath(Path.Combine(roots.LocalAppData, "Packages", app.PackageFamilyName));
                if (pfnDir.Length > 0
                    && claimedPackages.Add(app.PackageFamilyName)
                    && policy.IsClaimableAppDirectory(pfnDir)
                    && fs.DirectoryExistsSafe(pfnDir))
                {
                    rawClaims.Add(new DirectoryClaim(
                        app.InstanceKey, pfnDir, AppStorageBucketKind.UserData,
                        AppDataFolderKind.StorePackage, OwnershipConfidence.Verified,
                        "StorePfn", Priority: 100, ExcludedSubPaths: []));
                }
            }

            if (!string.IsNullOrWhiteSpace(app.InstallLocation))
            {
                var normInstall = AppStoragePathPolicy.NormalizePath(app.InstallLocation);
                if (normInstall.Length > 0
                    && policy.IsClaimableAppDirectory(normInstall)
                    && fs.DirectoryExistsSafe(normInstall))
                {
                    rawClaims.Add(new DirectoryClaim(
                        app.InstanceKey, normInstall, AppStorageBucketKind.InstallBinary,
                        AppDataFolderKind.Generic, OwnershipConfidence.Verified,
                        "StorePackageRoot", Priority: 100, ExcludedSubPaths: []));
                }
            }
        }

        // Priority 2: Desktop InstallLocation (safe, non-shared)
        var exactClaimPaths = new HashSet<string>(rawClaims.Select(c => c.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps.Where(a => a.Kind == AppInstallKind.Desktop).OrderBy(a => a.InstanceKey, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(app.InstallLocation))
            {
                continue;
            }

            var norm = AppStoragePathPolicy.NormalizePath(app.InstallLocation);
            if (norm.Length == 0 || !policy.IsClaimableAppDirectory(norm) || !fs.DirectoryExistsSafe(norm))
            {
                continue;
            }

            if (exactClaimPaths.Add(norm))
            {
                rawClaims.Add(new DirectoryClaim(
                    app.InstanceKey, norm, AppStorageBucketKind.InstallBinary,
                    AppDataFolderKind.Generic, OwnershipConfidence.Verified,
                    "InstallLocation", Priority: 90, ExcludedSubPaths: []));
            }
        }

        // Priority 3: Curated Publisher + Product rules
        foreach (var app in apps.Where(a => a.Kind == AppInstallKind.Desktop).OrderBy(a => a.InstanceKey, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var rule in CuratedRules)
            {
                if (!ContainsIgnoreCase(app.Publisher, rule.PublisherToken)
                    || !ContainsIgnoreCase(app.Name, rule.NameToken))
                {
                    continue;
                }

                var baseRoot = rule.RootKind switch
                {
                    "Local" => roots.LocalAppData,
                    "Roaming" => roots.AppData,
                    "ProgramData" => roots.ProgramData,
                    _ => "",
                };
                if (string.IsNullOrWhiteSpace(baseRoot))
                {
                    continue;
                }

                var candidate = AppStoragePathPolicy.NormalizePath(Path.Combine(baseRoot, rule.RelativePath));
                if (candidate.Length > 0
                    && policy.IsClaimableAppDirectory(candidate)
                    && fs.DirectoryExistsSafe(candidate)
                    && exactClaimPaths.Add(candidate))
                {
                    rawClaims.Add(new DirectoryClaim(
                        app.InstanceKey, candidate, AppStorageBucketKind.UserData,
                        rule.FolderKind, OwnershipConfidence.High,
                        "CuratedRule", Priority: 80, ExcludedSubPaths: []));
                }
            }
        }

        // Priority 4 & 5: Unambiguous <Publisher>\<Product> and unique exact product name under AppData / ProgramData
        var searchRoots = new[] { roots.LocalAppData, roots.AppData, roots.ProgramData }
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(AppStoragePathPolicy.NormalizePath)
            .Where(r => r.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Pre-index top-level normalized app names to detect ambiguity (multiple apps sharing one name)
        var nameCounts = apps
            .Where(a => a.Kind == AppInstallKind.Desktop)
            .GroupBy(a => NormalizeProductName(a.Name), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        foreach (var app in apps.Where(a => a.Kind == AppInstallKind.Desktop).OrderBy(a => a.InstanceKey, StringComparer.OrdinalIgnoreCase))
        {
            var prodName = NormalizeProductName(app.Name);
            var pubName = NormalizeProductName(app.Publisher);
            if (prodName.Length < 4 || GenericStopWords.Contains(prodName) || policy.IsBlockedVendorName(prodName))
            {
                continue;
            }

            // Priority 4: Publisher\Product
            if (pubName.Length >= 3)
            {
                foreach (var root in searchRoots)
                {
                    var candidate = AppStoragePathPolicy.NormalizePath(Path.Combine(root, pubName, prodName));
                    if (candidate.Length > 0
                        && !IsOverlapWithExistingInstallOrHigher(candidate, exactClaimPaths)
                        && policy.IsClaimableAppDirectory(candidate)
                        && fs.DirectoryExistsSafe(candidate)
                        && exactClaimPaths.Add(candidate))
                    {
                        rawClaims.Add(new DirectoryClaim(
                            app.InstanceKey, candidate, AppStorageBucketKind.UserData,
                            AppDataFolderKind.Generic, OwnershipConfidence.High,
                            "PublisherProduct", Priority: 60, ExcludedSubPaths: []));
                    }
                }
            }

            // Priority 5: Unique exact app name
            if (nameCounts.TryGetValue(prodName, out var count) && count == 1)
            {
                foreach (var root in searchRoots)
                {
                    var candidate = AppStoragePathPolicy.NormalizePath(Path.Combine(root, prodName));
                    if (candidate.Length > 0
                        && !IsOverlapWithExistingInstallOrHigher(candidate, exactClaimPaths)
                        && policy.IsClaimableAppDirectory(candidate)
                        && fs.DirectoryExistsSafe(candidate)
                        && exactClaimPaths.Add(candidate))
                    {
                        rawClaims.Add(new DirectoryClaim(
                            app.InstanceKey, candidate, AppStorageBucketKind.UserData,
                            AppDataFolderKind.Generic, OwnershipConfidence.Ambiguous,
                            "ExactNameMatch", Priority: 40, ExcludedSubPaths: []));
                    }
                }
            }
        }

        // Resolve parent/child overlaps deterministically: parent excludes any claimed strict descendant!
        var resolved = new List<DirectoryClaim>(rawClaims.Count);
        foreach (var claim in rawClaims.OrderByDescending(c => c.Priority).ThenByDescending(c => c.Path.Length).ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase))
        {
            var excluded = rawClaims
                .Where(other => !string.Equals(other.Path, claim.Path, StringComparison.OrdinalIgnoreCase)
                    && AppStoragePathPolicy.IsStrictChildOf(other.Path, claim.Path))
                .Select(other => other.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            resolved.Add(claim with { ExcludedSubPaths = excluded });
        }

        return new AppCorrelationPlan(apps, resolved);
    }

    public static AppStorageBucketKind ClassifyBucket(
        DirectoryClaim claim,
        string relativePathFromClaimRoot)
    {
        if (claim.DefaultBucket == AppStorageBucketKind.InstallBinary)
        {
            return AppStorageBucketKind.InstallBinary;
        }

        if (string.IsNullOrEmpty(relativePathFromClaimRoot))
        {
            return AppStorageBucketKind.UserData;
        }

        var parts = relativePathFromClaimRoot.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return AppStorageBucketKind.UserData;
        }

        switch (claim.FolderKind)
        {
            case AppDataFolderKind.StorePackage:
                if (StoreCacheTopFolders.Contains(parts[0]))
                {
                    return AppStorageBucketKind.Cache;
                }

                if (parts.Length >= 2
                    && string.Equals(parts[0], "AC", StringComparison.OrdinalIgnoreCase)
                    && (string.Equals(parts[1], "INetCache", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(parts[1], "Temp", StringComparison.OrdinalIgnoreCase)))
                {
                    return AppStorageBucketKind.Cache;
                }

                return AppStorageBucketKind.UserData;

            case AppDataFolderKind.FirefoxRoot:
                return parts.Any(p => FirefoxCacheFolderNames.Contains(p))
                    ? AppStorageBucketKind.Cache
                    : AppStorageBucketKind.UserData;

            case AppDataFolderKind.ChromiumUserData:
                if (parts.Length >= 1 && GenericCacheFolderNames.Contains(parts[0]))
                {
                    return AppStorageBucketKind.Cache;
                }

                if (parts.Length >= 2 && IsProfileDirectory(parts[0]) && GenericCacheFolderNames.Contains(parts[1]))
                {
                    return AppStorageBucketKind.Cache;
                }

                return AppStorageBucketKind.UserData;

            default:
                // Generic AppData: only top-level or direct profile subfolder exact cache names.
                if (parts.Length >= 1 && GenericCacheFolderNames.Contains(parts[0]))
                {
                    return AppStorageBucketKind.Cache;
                }

                if (parts.Length >= 2 && IsProfileDirectory(parts[0]) && GenericCacheFolderNames.Contains(parts[1]))
                {
                    return AppStorageBucketKind.Cache;
                }

                return AppStorageBucketKind.UserData;
        }
    }

    public static string NormalizeProductName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "";
        }

        var cleaned = raw.Trim();
        for (var i = 0; i < 2; i++)
        {
            cleaned = TrailingVersionOrArchRegex().Replace(cleaned, "").Trim();
        }

        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            cleaned = cleaned.Replace(ch.ToString(), "");
        }

        return cleaned.Trim();
    }

    private static bool IsProfileDirectory(string name) =>
        string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsIgnoreCase(string? haystack, string needle) =>
        !string.IsNullOrWhiteSpace(haystack) && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static bool IsOverlapWithExistingInstallOrHigher(string candidate, HashSet<string> existingPaths) =>
        existingPaths.Any(p =>
            string.Equals(p, candidate, StringComparison.OrdinalIgnoreCase)
            || AppStoragePathPolicy.IsStrictChildOf(p, candidate)
            || AppStoragePathPolicy.IsStrictChildOf(candidate, p));
}
