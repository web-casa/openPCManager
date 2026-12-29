using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using OpenPCManager.Core.Space;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Windows;

/// <summary>
/// Lossless, read-only catalog of installed desktop and Store applications for storage correlation.
/// Does NOT deduplicate by DisplayName|Version and does NOT perform eager disk icon scanning.
/// Resolves Store PackageFamilyName via Win32 <c>PackageFamilyNameFromFullName</c>.
/// </summary>
public sealed class AppStorageCatalog : IAppStorageCatalog, IPackageIdentityResolver
{
    private const string UninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string WowUninstallSubKey = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string InboxAppsSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\InboxApplications";
    private const string UserPackagesSubKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 122;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int PackageFamilyNameFromFullName(
        string packageFullName,
        ref uint packageFamilyNameLength,
        StringBuilder? packageFamilyName);

    public string? TryGetPackageFamilyName(string packageFullName)
    {
        if (string.IsNullOrWhiteSpace(packageFullName) || !UninstallPolicy.IsValidStorePackageFullName(packageFullName))
        {
            return null;
        }

        try
        {
            uint len = 0;
            var rc = PackageFamilyNameFromFullName(packageFullName, ref len, null);
            if (rc != ErrorInsufficientBuffer || len is 0 or > 256)
            {
                return null;
            }

            var sb = new StringBuilder((int)len);
            rc = PackageFamilyNameFromFullName(packageFullName, ref len, sb);
            return rc == ErrorSuccess ? sb.ToString() : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    public Task<AppCatalogSnapshot> ReadAsync(CancellationToken cancel = default) =>
        Task.Run(() => ReadCore(cancel), cancel);

    private AppCatalogSnapshot ReadCore(CancellationToken cancel)
    {
        var items = new List<AppCatalogItem>();
        var skipped = 0;

        skipped += ReadDesktopKey(items, Registry.CurrentUser, UninstallSubKey, AppRegistryScope.CurrentUser, cancel);
        skipped += ReadDesktopKey(items, Registry.LocalMachine, UninstallSubKey, AppRegistryScope.LocalMachine64, cancel);
        skipped += ReadDesktopKey(items, Registry.LocalMachine, WowUninstallSubKey, AppRegistryScope.LocalMachine32, cancel);
        skipped += ReadStorePackages(items, cancel);

        return new AppCatalogSnapshot(items, skipped);
    }

    private static int ReadDesktopKey(
        List<AppCatalogItem> target,
        RegistryKey hive,
        string subKeyPath,
        AppRegistryScope scope,
        CancellationToken cancel)
    {
        var skipped = 0;
        try
        {
            using var parent = hive.OpenSubKey(subKeyPath, writable: false);
            if (parent is null)
            {
                return 0;
            }

            foreach (var childName in parent.GetSubKeyNames())
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    using var key = parent.OpenSubKey(childName, writable: false);
                    if (key is null)
                    {
                        skipped++;
                        continue;
                    }

                    if (key.GetValue("SystemComponent") is int sc && sc == 1)
                    {
                        continue;
                    }

                    if (key.GetValue("ParentKeyName") is string pk && !string.IsNullOrWhiteSpace(pk))
                    {
                        continue;
                    }

                    var releaseType = key.GetValue("ReleaseType") as string;
                    if (releaseType is not null
                        && (releaseType.Equals("Update", StringComparison.OrdinalIgnoreCase)
                            || releaseType.Equals("Hotfix", StringComparison.OrdinalIgnoreCase)
                            || releaseType.Equals("Security Update", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var displayName = (key.GetValue("DisplayName") as string)?.Trim();
                    var uninstallCmd = (key.GetValue("UninstallString") as string)?.Trim();
                    if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(uninstallCmd))
                    {
                        continue;
                    }

                    var version = (key.GetValue("DisplayVersion") as string)?.Trim() ?? "";
                    var publisher = (key.GetValue("Publisher") as string)?.Trim() ?? "";
                    var installLocation = (key.GetValue("InstallLocation") as string)?.Trim();
                    long? regEstBytes = key.GetValue("EstimatedSize") switch
                    {
                        int i when i > 0 => i * 1024L,
                        long l when l > 0 => l * 1024L,
                        _ => null,
                    };
                    var isProtected = key.GetValue("NoRemove") is int nr && nr == 1;
                    var instanceKey = $"{scope}:{childName}";
                    var groupKey = $"{displayName}|{version}".ToLowerInvariant();

                    target.Add(new AppCatalogItem(
                        InstanceKey: instanceKey,
                        DisplayGroupKey: groupKey,
                        Name: displayName,
                        Publisher: publisher,
                        Version: version,
                        Kind: AppInstallKind.Desktop,
                        Scope: scope,
                        RegistryEstimatedBytes: regEstBytes,
                        InstallLocation: string.IsNullOrWhiteSpace(installLocation) ? null : installLocation,
                        PackageFullName: null,
                        PackageFamilyName: null,
                        IconLocation: null,
                        IsProtected: isProtected));
                }
                catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    skipped++;
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            skipped++;
        }

        return skipped;
    }

    private int ReadStorePackages(List<AppCatalogItem> target, CancellationToken cancel)
    {
        var skipped = 0;
        var inbox = ReadInboxPackages();
        var windowsAppsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        var expectedAppsDir = Path.GetFullPath(windowsAppsDir).TrimEnd('\\', '/');

        try
        {
            using var parent = Registry.CurrentUser.OpenSubKey(UserPackagesSubKey, writable: false);
            if (parent is null)
            {
                return 0;
            }

            foreach (var pkgFullName in parent.GetSubKeyNames())
            {
                cancel.ThrowIfCancellationRequested();
                if (!UninstallPolicy.IsValidStorePackageFullName(pkgFullName)
                    || inbox.Contains(pkgFullName)
                    || UninstallPolicy.IsProtectedStorePackage(pkgFullName))
                {
                    continue;
                }

                try
                {
                    using var key = parent.OpenSubKey(pkgFullName, writable: false);
                    var rootFolder = key?.GetValue("PackageRootFolder") as string;
                    if (string.IsNullOrWhiteSpace(rootFolder) || !Path.IsPathFullyQualified(rootFolder))
                    {
                        continue;
                    }

                    var fullRoot = Path.GetFullPath(rootFolder).TrimEnd('\\', '/');
                    if (!fullRoot.StartsWith(expectedAppsDir + "\\", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var pfn = TryGetPackageFamilyName(pkgFullName);
                    if (string.IsNullOrWhiteSpace(pfn))
                    {
                        skipped++;
                        continue;
                    }

                    var (isFramework, isNonRemovable, manifestName, manifestPublisher) = ReadLightManifest(Path.Combine(fullRoot, "AppxManifest.xml"));
                    if (isFramework)
                    {
                        continue;
                    }

                    var rawName = key?.GetValue("DisplayName") as string;
                    var displayName = !string.IsNullOrWhiteSpace(rawName) && !rawName.StartsWith("@{", StringComparison.Ordinal)
                        ? rawName.Trim()
                        : !string.IsNullOrWhiteSpace(manifestName) && !manifestName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
                            ? manifestName.Trim()
                            : pfn.Split('_')[0];

                    var publisher = !string.IsNullOrWhiteSpace(manifestPublisher) && !manifestPublisher.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
                        ? manifestPublisher.Trim()
                        : "";

                    var parts = pkgFullName.Split('_');
                    var version = parts.Length >= 2 ? parts[1] : "";

                    target.Add(new AppCatalogItem(
                        InstanceKey: $"Store:{pkgFullName}",
                        DisplayGroupKey: $"store:{pfn}".ToLowerInvariant(),
                        Name: displayName,
                        Publisher: publisher,
                        Version: version,
                        Kind: AppInstallKind.Store,
                        Scope: AppRegistryScope.StoreCurrentUser,
                        RegistryEstimatedBytes: null,
                        InstallLocation: fullRoot,
                        PackageFullName: pkgFullName,
                        PackageFamilyName: pfn,
                        IconLocation: null,
                        IsProtected: isNonRemovable));
                }
                catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    skipped++;
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            skipped++;
        }

        return skipped;
    }

    private static HashSet<string> ReadInboxPackages()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(InboxAppsSubKey, writable: false);
            if (key is null)
            {
                return set;
            }

            foreach (var name in key.GetSubKeyNames())
            {
                set.Add(name);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }

        return set;
    }

    private static (bool IsFramework, bool IsNonRemovable, string? DisplayName, string? Publisher) ReadLightManifest(string manifestPath)
    {
        try
        {
            if (!File.Exists(manifestPath) || (File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0)
            {
                return (true, false, null, null);
            }

            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var fs = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var xr = XmlReader.Create(fs, settings);
            var doc = XDocument.Load(xr);
            var root = doc.Root;
            if (root is null)
            {
                return (true, false, null, null);
            }

            var props = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
            var frameworkText = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "Framework")?.Value;
            var resourceText = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "ResourcePackage")?.Value;
            if (string.Equals(frameworkText, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(resourceText, "true", StringComparison.OrdinalIgnoreCase))
            {
                return (true, false, null, null);
            }

            var displayName = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value;
            var publisher = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "PublisherDisplayName")?.Value;
            var app = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "Application");
            var nonRemovable = string.Equals(
                app?.Attribute("NonRemovable")?.Value, "true", StringComparison.OrdinalIgnoreCase);
            return (false, nonRemovable, displayName, publisher);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException)
        {
            return (false, false, null, null);
        }
    }
}
