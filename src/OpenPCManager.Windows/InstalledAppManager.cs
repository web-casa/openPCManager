using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Windows;

/// <summary>
/// Reads installed desktop applications and non-system Microsoft Store packages for the current
/// user, and launches vendor uninstallers at standard (non-elevated) privileges only.
/// Never invokes <c>OpenPCManager.Helper</c> and never runs silent batch uninstall.
/// </summary>
public sealed partial class InstalledAppManager : IInstalledAppReader, IUninstallLauncher
{
    private const string UninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string WowUninstallSubKey = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string InboxAppsSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\InboxApplications";
    private const string UserPackagesSubKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    private const string MachineInstallerProductsSubKey = @"SOFTWARE\Classes\Installer\Products";
    private const string UserInstallerProductsSubKey = @"SOFTWARE\Microsoft\Installer\Products";
    private const long MaxStoreLogoBytes = 4 * 1024 * 1024;
    private const FileAttributes CloudPlaceholderAttributes =
        FileAttributes.Offline | (FileAttributes)0x00400000 | (FileAttributes)0x00040000;

    private static readonly string[] IgnoredExeTokens =
        ["unins", "setup", "update", "crash", "helper", "redist", "elevat"];

    private static readonly string[] AllowedStoreLogoExtensions = [".png", ".jpg", ".jpeg", ".ico"];

    [GeneratedRegex(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}", RegexOptions.CultureInvariant)]
    private static partial Regex ProductGuidRegex();

    public IReadOnlyList<InstalledSoftware> ListAll()
    {
        var list = new List<InstalledSoftware>();
        var seenDesktop = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ReadDesktopUninstallKey(list, seenDesktop, Registry.CurrentUser, UninstallSubKey, AppRegistryScope.CurrentUser);
        ReadDesktopUninstallKey(list, seenDesktop, Registry.LocalMachine, UninstallSubKey, AppRegistryScope.LocalMachine64);
        ReadDesktopUninstallKey(list, seenDesktop, Registry.LocalMachine, WowUninstallSubKey, AppRegistryScope.LocalMachine32);
        ReadStorePackages(list);

        return list
            .OrderByDescending(a => a.EstimatedBytes)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public UninstallResult Launch(InstalledSoftware app, UninstallCommandSpec? desktopSpec, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (RuntimeEnvironmentDetector.IsCurrentProcessElevated())
        {
            return new(app.Id, app.Name, UninstallStatus.BlockedElevated, "Cannot launch uninstallers while elevated.");
        }

        if (app.IsProtected)
        {
            return new(app.Id, app.Name, UninstallStatus.Protected, "Protected system component cannot be uninstalled.");
        }

        if (cancel.IsCancellationRequested)
        {
            return new(app.Id, app.Name, UninstallStatus.Cancelled);
        }

        if (app.Kind == AppInstallKind.Store)
        {
            return LaunchStoreUninstall(app, cancel);
        }

        if (desktopSpec is null || !File.Exists(desktopSpec.FilePath) || FileCleaner.HasReparsePointOnPath(desktopSpec.FilePath))
        {
            return new(app.Id, app.Name, UninstallStatus.InvalidCommand, "Uninstaller executable is missing or unsafe.");
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = desktopSpec.FilePath,
                Arguments = desktopSpec.Arguments,
                UseShellExecute = true,
            };
            using var proc = Process.Start(psi);
            return proc is not null
                ? new(app.Id, app.Name, UninstallStatus.Launched)
                : new(app.Id, app.Name, UninstallStatus.Failed, "Uninstaller process did not start.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new(app.Id, app.Name, UninstallStatus.Cancelled);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new(app.Id, app.Name, UninstallStatus.Failed, ex.Message);
        }
    }

    private static UninstallResult LaunchStoreUninstall(InstalledSoftware app, CancellationToken cancel)
    {
        var pkg = app.PackageFullName;
        if (!UninstallPolicy.IsValidStorePackageFullName(pkg) || UninstallPolicy.IsProtectedStorePackage(pkg))
        {
            return new(app.Id, app.Name, UninstallStatus.InvalidCommand, "Invalid or protected Store package.");
        }

        var psPath = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        if (!File.Exists(psPath))
        {
            return new(app.Id, app.Name, UninstallStatus.Failed, "Windows PowerShell was not found.");
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = psPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-Command");
            // PackageFullName is strictly validated to [A-Za-z0-9._+-], safe inside single quotes.
            psi.ArgumentList.Add($"Remove-AppxPackage -Package '{pkg}' -ErrorAction Stop");

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return new(app.Id, app.Name, UninstallStatus.Failed, "Could not start package removal.");
            }

            // Drain stderr asynchronously before waiting so the child can never deadlock on a full pipe buffer.
            var stderrTask = proc.StandardError.ReadToEndAsync();
            while (!proc.WaitForExit(200))
            {
                if (cancel.IsCancellationRequested)
                {
                    try
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                    {
                    }

                    return new(app.Id, app.Name, UninstallStatus.Cancelled);
                }
            }

            var stderr = "";
            try
            {
                stderr = stderrTask.GetAwaiter().GetResult().Trim();
            }
            catch (IOException)
            {
            }

            return proc.ExitCode == 0
                ? new(app.Id, app.Name, UninstallStatus.Completed)
                : new(app.Id, app.Name, UninstallStatus.Failed, stderr);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new(app.Id, app.Name, UninstallStatus.Failed, ex.Message);
        }
    }

    private static void ReadDesktopUninstallKey(
        List<InstalledSoftware> list, HashSet<string> seen,
        RegistryKey root, string subKeyPath, AppRegistryScope scope)
    {
        try
        {
            using var parent = root.OpenSubKey(subKeyPath, writable: false);
            if (parent is null)
            {
                return;
            }

            foreach (var childName in parent.GetSubKeyNames())
            {
                try
                {
                    using var key = parent.OpenSubKey(childName, writable: false);
                    if (key is null)
                    {
                        continue;
                    }

                    if (key.GetValue("SystemComponent") is int sysComp && sysComp == 1)
                    {
                        continue;
                    }

                    if (key.GetValue("ParentKeyName") is string parentKey && !string.IsNullOrWhiteSpace(parentKey))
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
                    var dedupKey = $"{displayName}|{version}".ToLowerInvariant();
                    if (!seen.Add(dedupKey))
                    {
                        continue;
                    }

                    var estimatedKb = key.GetValue("EstimatedSize") switch
                    {
                        int i when i > 0 => (long)i,
                        long l when l > 0 => l,
                        _ => 0L,
                    };
                    var installDate = ParseInstallDate(key.GetValue("InstallDate") as string);
                    var installLocation = (key.GetValue("InstallLocation") as string)?.Trim();
                    var quietUninstallCmd = (key.GetValue("QuietUninstallString") as string)?.Trim();
                    var helpLink = (key.GetValue("HelpLink") as string)?.Trim();
                    var isProtected = (key.GetValue("NoRemove") is int noRemove && noRemove == 1)
                        || IsProtectedDesktopName(displayName, publisher);
                    var rawDisplayIcon = (key.GetValue("DisplayIcon") as string)?.Trim();
                    var iconLocation = ResolveDesktopIconLocation(
                        rawDisplayIcon, childName, uninstallCmd, installLocation, displayName);

                    var id = UninstallPolicy.MakeId(scope, childName);
                    list.Add(new InstalledSoftware(
                        id, displayName, publisher, version, AppInstallKind.Desktop, scope,
                        estimatedKb * 1024L, installDate,
                        string.IsNullOrWhiteSpace(installLocation) ? null : installLocation,
                        uninstallCmd, PackageFullName: null, isProtected,
                        RegistryKeyName: childName,
                        QuietUninstallCommand: string.IsNullOrWhiteSpace(quietUninstallCmd) ? null : quietUninstallCmd,
                        HelpLink: string.IsNullOrWhiteSpace(helpLink) ? null : helpLink,
                        IconLocation: iconLocation));
                }
                catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }
    }

    private static void ReadStorePackages(List<InstalledSoftware> list)
    {
        var inbox = ReadInboxPackages();
        var windowsAppsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        try
        {
            using var parent = Registry.CurrentUser.OpenSubKey(UserPackagesSubKey, writable: false);
            if (parent is null)
            {
                return;
            }

            foreach (var pkgFullName in parent.GetSubKeyNames())
            {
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

                    var expectedAppsDir = Path.GetFullPath(windowsAppsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    var fullRoot = Path.GetFullPath(rootFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (!fullRoot.StartsWith(expectedAppsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var manifestPath = Path.Combine(fullRoot, "AppxManifest.xml");
                    if (!File.Exists(manifestPath))
                    {
                        continue;
                    }

                    // Standard users can traverse C:\Program Files\WindowsApps\<pkg> but cannot open
                    // the WindowsApps directory itself, so check ReparsePoint on the package, manifest,
                    // and canonicalize the manifest path instead of walking the ACL-locked parent.
                    var canonManifest = NativeFiles.CanonicalPath(manifestPath);
                    if (string.IsNullOrEmpty(canonManifest)
                        || !canonManifest.StartsWith(expectedAppsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || IsReparsePoint(fullRoot)
                        || IsReparsePoint(manifestPath))
                    {
                        continue;
                    }

                    var (isFrameworkOrResource, isNonRemovable, manifestDisplayName, manifestPublisher, square44Logo, propsLogo, square150Logo) = ParseManifest(canonManifest);
                    if (isFrameworkOrResource)
                    {
                        continue;
                    }

                    var rawName = key?.GetValue("DisplayName") as string;
                    var resolvedName = ResolveDisplayName(rawName, manifestDisplayName, pkgFullName);
                    var resolvedPublisher = ResolvePublisher(manifestPublisher, pkgFullName);
                    var version = ParseStoreVersion(pkgFullName);
                    var iconLocation = TryResolveStoreLogoPath(fullRoot, expectedAppsDir, square44Logo, propsLogo, square150Logo);
                    var id = UninstallPolicy.MakeId(AppRegistryScope.StoreCurrentUser, pkgFullName);
                    list.Add(new InstalledSoftware(
                        id, resolvedName, resolvedPublisher, version, AppInstallKind.Store,
                        AppRegistryScope.StoreCurrentUser, EstimatedBytes: 0, InstalledOn: null,
                        InstallLocation: fullRoot, UninstallCommand: null,
                        PackageFullName: pkgFullName, IsProtected: isNonRemovable,
                        RegistryKeyName: pkgFullName,
                        IconLocation: iconLocation));
                }
                catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }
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

    private static (bool Skip, bool NonRemovable, string DisplayName, string Publisher, string Square44Logo, string PropsLogo, string Square150Logo) ParseManifest(string path)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(path, settings);
            var doc = XDocument.Load(reader);
            var root = doc.Root;
            if (root is null)
            {
                return (true, true, "", "", "", "", "");
            }

            var props = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
            var framework = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "Framework")?.Value;
            var resourcePkg = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "ResourcePackage")?.Value;
            var nonRemovableAttr = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "NonRemovable")?.Value;
            if (string.Equals(framework, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(resourcePkg, "true", StringComparison.OrdinalIgnoreCase))
            {
                return (true, true, "", "", "", "", "");
            }

            var displayName = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value ?? "";
            var publisher = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "PublisherDisplayName")?.Value ?? "";
            var propsLogo = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "Logo")?.Value ?? "";
            var visualElements = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
            var square44Logo = visualElements?.Attribute("Square44x44Logo")?.Value ?? "";
            var square150Logo = visualElements?.Attribute("Square150x150Logo")?.Value ?? "";
            var nonRemovable = string.Equals(nonRemovableAttr, "true", StringComparison.OrdinalIgnoreCase);
            return (false, nonRemovable, displayName, publisher, square44Logo, propsLogo, square150Logo);
        }
        catch
        {
            return (true, true, "", "", "", "", "");
        }
    }

    internal static string? TryResolveStoreLogoPath(string fullRoot, string expectedAppsDir, params string?[] relativeLogos)
    {
        if (string.IsNullOrWhiteSpace(fullRoot) || string.IsNullOrWhiteSpace(expectedAppsDir))
        {
            return null;
        }

        var normalizedRoot = Path.GetFullPath(fullRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normalizedAppsDir = Path.GetFullPath(expectedAppsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;
        var appsPrefix = normalizedAppsDir + Path.DirectorySeparatorChar;

        foreach (var rawLogo in relativeLogos)
        {
            if (string.IsNullOrWhiteSpace(rawLogo))
            {
                continue;
            }

            var rel = rawLogo.Trim().Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(rel) || rel.Contains("..", StringComparison.Ordinal) || rel.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                continue;
            }

            try
            {
                var combined = Path.GetFullPath(Path.Combine(normalizedRoot, rel));
                if (!combined.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var logoDir = Path.GetDirectoryName(combined);
                var stem = Path.GetFileNameWithoutExtension(combined);
                var ext = Path.GetExtension(combined);
                if (string.IsNullOrEmpty(logoDir)
                    || string.IsNullOrEmpty(stem)
                    || !AllowedStoreLogoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)
                    || (!string.Equals(logoDir, normalizedRoot, StringComparison.OrdinalIgnoreCase)
                        && !logoDir.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    || !Directory.Exists(logoDir))
                {
                    continue;
                }

                var pattern = stem + "*" + ext;
                var candidates = Directory.EnumerateFiles(logoDir, pattern, SearchOption.TopDirectoryOnly)
                    .Take(128)
                    .Select(path => (Path: path, Score: ScoreStoreLogoCandidate(Path.GetFileName(path), stem, ext)))
                    .Where(x => x.Score >= 0)
                    .OrderBy(x => x.Score)
                    .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase);

                foreach (var (candidate, _) in candidates)
                {
                    if (!IsSafeStoreLogoFile(candidate, rootPrefix, appsPrefix))
                    {
                        continue;
                    }

                    return candidate;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
            }
        }

        return null;
    }

    private static int ScoreStoreLogoCandidate(string fileName, string stem, string ext)
    {
        if (!fileName.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
            || !fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
        {
            return -1;
        }

        var exact = string.Equals(fileName, stem + ext, StringComparison.OrdinalIgnoreCase);
        var suffix = fileName[stem.Length..^ext.Length];
        if (!exact && suffix.Length > 0 && suffix[0] is not '.' and not '_')
        {
            return -1;
        }

        var lower = suffix.ToLowerInvariant();
        if (lower.Contains("contrast-black", StringComparison.Ordinal)
            || lower.Contains("contrast-white", StringComparison.Ordinal)
            || lower.Contains("contrast-high", StringComparison.Ordinal))
        {
            return 200;
        }

        if (lower.Contains("targetsize-48_altform-unplated", StringComparison.Ordinal)) return 1;
        if (lower.Contains("targetsize-64_altform-unplated", StringComparison.Ordinal)) return 2;
        if (lower.Contains("scale-200", StringComparison.Ordinal)) return 3;
        if (lower.Contains("targetsize-32_altform-unplated", StringComparison.Ordinal)) return 4;
        if (lower.Contains("targetsize-48_altform-lightunplated", StringComparison.Ordinal)) return 5;
        if (lower.Contains("targetsize-48", StringComparison.Ordinal)) return 6;
        if (lower.Contains("targetsize-64", StringComparison.Ordinal)) return 7;
        if (lower.Contains("scale-150", StringComparison.Ordinal)) return 8;
        if (lower.Contains("scale-125", StringComparison.Ordinal)) return 9;
        if (lower.Contains("scale-100", StringComparison.Ordinal)) return 10;
        if (lower.Contains("targetsize-32", StringComparison.Ordinal)) return 11;
        if (lower.Contains("targetsize-256", StringComparison.Ordinal)) return 12;
        if (exact) return 15;
        return 50;
    }

    private static bool IsSafeStoreLogoFile(string candidate, string rootPrefix, string appsPrefix)
    {
        try
        {
            var attrs = File.GetAttributes(NativeFiles.Extended(candidate));
            if (attrs.HasFlag(FileAttributes.Directory)
                || attrs.HasFlag(FileAttributes.ReparsePoint)
                || IsCloudPlaceholder(attrs))
            {
                return false;
            }

            var canon = NativeFiles.CanonicalPath(candidate);
            if (string.IsNullOrEmpty(canon)
                || !canon.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
                || !canon.StartsWith(appsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var info = new FileInfo(NativeFiles.Extended(candidate));
            return info.Exists && info.Length is > 0 and <= MaxStoreLogoBytes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static string? ResolveDesktopIconLocation(
        string? rawDisplayIcon,
        string registryKeyName,
        string uninstallCmd,
        string? installLocation,
        string displayName)
    {
        // 1. Explicit DisplayIcon value (with fallback to installLocation for stale auto-update folders).
        if (UninstallPolicy.TryParseIconLocation(rawDisplayIcon, Environment.ExpandEnvironmentVariables, out var iconPath, out var iconIndex))
        {
            if (IsSafeDesktopIconFile(iconPath))
            {
                return FormatIconSpec(iconPath, iconIndex);
            }

            if (!File.Exists(iconPath) && IsSafeLocalDirectory(installLocation))
            {
                var fileName = Path.GetFileName(iconPath);
                if (!string.IsNullOrEmpty(fileName))
                {
                    var fallbackInInstallDir = Path.Combine(installLocation!, fileName);
                    if (IsSafeDesktopIconFile(fallbackInInstallDir))
                    {
                        return FormatIconSpec(fallbackInInstallDir, iconIndex);
                    }
                }
            }
        }

        // 2. Windows Installer ProductIcon for MSI-based packages.
        var msiGuid = Guid.TryParse(registryKeyName, out _) ? registryKeyName : ExtractMsiGuid(uninstallCmd);
        if (msiGuid is not null && UninstallPolicy.TryCompressMsiProductCode(msiGuid, out var compressed))
        {
            var msiIcon = ReadMsiProductIcon(Registry.LocalMachine, MachineInstallerProductsSubKey + "\\" + compressed)
                ?? ReadMsiProductIcon(Registry.CurrentUser, UserInstallerProductsSubKey + "\\" + compressed);
            if (msiIcon is not null)
            {
                return msiIcon;
            }
        }

        // 3. Primary executable directly inside InstallLocation.
        if (IsSafeLocalDirectory(installLocation))
        {
            var exe = FindPrimaryExecutable(installLocation!, displayName);
            if (exe is not null)
            {
                return exe;
            }
        }

        // 4. Validated non-MSI vendor uninstaller executable as a last resort.
        if (UninstallPolicy.TryParseDesktopUninstallCommand(
                uninstallCmd, File.Exists, Environment.ExpandEnvironmentVariables, Environment.SystemDirectory, out var spec)
            && spec is { IsMsi: false }
            && IsSafeDesktopIconFile(spec.FilePath))
        {
            return spec.FilePath;
        }

        return null;
    }

    private static string? ExtractMsiGuid(string? uninstallCmd)
    {
        if (string.IsNullOrWhiteSpace(uninstallCmd)
            || !uninstallCmd.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var match = ProductGuidRegex().Match(uninstallCmd);
        return match.Success ? match.Value : null;
    }

    private static string? ReadMsiProductIcon(RegistryKey root, string subKeyPath)
    {
        try
        {
            using var key = root.OpenSubKey(subKeyPath, writable: false);
            var raw = (key?.GetValue("ProductIcon") as string)?.Trim();
            if (UninstallPolicy.TryParseIconLocation(raw, Environment.ExpandEnvironmentVariables, out var path, out var index)
                && IsSafeDesktopIconFile(path))
            {
                return FormatIconSpec(path, index);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }

        return null;
    }

    private static string? FindPrimaryExecutable(string installLocation, string displayName)
    {
        try
        {
            var candidates = Directory.EnumerateFiles(installLocation, "*.exe", SearchOption.TopDirectoryOnly)
                .Take(32)
                .Where(path =>
                {
                    var stem = Path.GetFileNameWithoutExtension(path);
                    return !IgnoredExeTokens.Any(tok => stem.Contains(tok, StringComparison.OrdinalIgnoreCase));
                })
                .ToList();

            if (candidates.Count == 0)
            {
                return null;
            }

            var tokens = displayName
                .Split([' ', '-', '_', '.', '(', ')'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => t.Length >= 3)
                .ToList();

            var match = candidates.FirstOrDefault(path =>
            {
                var stem = Path.GetFileNameWithoutExtension(path);
                return tokens.Any(tok => stem.Contains(tok, StringComparison.OrdinalIgnoreCase));
            });

            var chosen = match ?? (candidates.Count == 1 ? candidates[0] : null);
            return chosen is not null && IsSafeDesktopIconFile(chosen) ? chosen : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string FormatIconSpec(string path, int index) => index == 0 ? path : $"{path},{index}";

    private static bool IsSafeLocalDirectory(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && !path.StartsWith(@"\\", StringComparison.Ordinal)
        && !path.StartsWith("//", StringComparison.Ordinal)
        && Path.IsPathFullyQualified(path)
        && !(Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsUnc)
        && Directory.Exists(path)
        && !FileCleaner.HasReparsePointOnPath(path);

    private static bool IsSafeDesktopIconFile(string path)
    {
        try
        {
            if (!File.Exists(path) || FileCleaner.HasReparsePointOnPath(path))
            {
                return false;
            }

            var attrs = File.GetAttributes(NativeFiles.Extended(path));
            return !attrs.HasFlag(FileAttributes.Directory)
                && !attrs.HasFlag(FileAttributes.ReparsePoint)
                && !IsCloudPlaceholder(attrs);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsCloudPlaceholder(FileAttributes attrs) => (attrs & CloudPlaceholderAttributes) != 0;

    /// <summary>
    /// Checks whether <paramref name="path"/> is a safe, local, non-reparse, non-cloud-placeholder
    /// icon file, handling the traverse-only ACL on <c>Program Files\WindowsApps</c>.
    /// </summary>
    public static bool IsSafeLocalIconFile(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)
                || path.StartsWith(@"\\", StringComparison.Ordinal)
                || path.StartsWith("//", StringComparison.Ordinal)
                || !Path.IsPathFullyQualified(path)
                || (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsUnc)
                || !File.Exists(path))
            {
                return false;
            }

            var attrs = File.GetAttributes(NativeFiles.Extended(path));
            if (attrs.HasFlag(FileAttributes.Directory)
                || attrs.HasFlag(FileAttributes.ReparsePoint)
                || IsCloudPlaceholder(attrs))
            {
                return false;
            }

            var windowsAppsDir = Path.GetFullPath(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullPath = Path.GetFullPath(path);
            var windowsAppsPrefix = windowsAppsDir + Path.DirectorySeparatorChar;
            if (fullPath.StartsWith(windowsAppsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var canon = NativeFiles.CanonicalPath(fullPath);
                if (string.IsNullOrEmpty(canon)
                    || !canon.StartsWith(windowsAppsPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                var current = fullPath;
                while (current.StartsWith(windowsAppsPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var curAttrs = File.GetAttributes(NativeFiles.Extended(current));
                    if (curAttrs.HasFlag(FileAttributes.ReparsePoint) || IsCloudPlaceholder(curAttrs))
                    {
                        return false;
                    }

                    var parent = Path.GetDirectoryName(current)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }

                    current = parent;
                }

                return true;
            }

            return !FileCleaner.HasReparsePointOnPath(fullPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static string ResolveDisplayName(string? regName, string manifestName, string packageFullName)
    {
        if (!string.IsNullOrWhiteSpace(regName))
        {
            if (regName.StartsWith("@{", StringComparison.Ordinal))
            {
                var resolved = TryLoadIndirectString(regName);
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    return resolved;
                }
            }
            else if (!regName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
            {
                return regName;
            }
        }

        if (!string.IsNullOrWhiteSpace(manifestName)
            && !manifestName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
        {
            return manifestName;
        }

        var underscore = packageFullName.IndexOf('_');
        return underscore > 0 ? packageFullName[..underscore] : packageFullName;
    }

    private static string ResolvePublisher(string? manifestPublisher, string packageFullName)
    {
        if (string.IsNullOrWhiteSpace(manifestPublisher))
        {
            return "";
        }

        var trimmed = manifestPublisher.Trim();
        if (trimmed.StartsWith("@{", StringComparison.Ordinal))
        {
            var resolved = TryLoadIndirectString(trimmed);
            return !string.IsNullOrWhiteSpace(resolved) && !resolved.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
                ? resolved.Trim()
                : "";
        }

        if (trimmed.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = TryLoadIndirectString($"@{{{packageFullName}?{trimmed}}}");
            return !string.IsNullOrWhiteSpace(resolved) && !resolved.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
                ? resolved.Trim()
                : "";
        }

        return trimmed;
    }

    private static string ParseStoreVersion(string packageFullName)
    {
        var parts = packageFullName.Split('_');
        return parts.Length >= 2 ? parts[1] : "";
    }

    private static DateTimeOffset? ParseInstallDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length != 8)
        {
            return null;
        }

        return DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt)
            ? new DateTimeOffset(dt)
            : null;
    }

    private static bool IsProtectedDesktopName(string name, string publisher)
    {
        if (name.StartsWith("openPCManager", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
            && (name.Contains("Visual C++", StringComparison.OrdinalIgnoreCase)
                || name.Contains(".NET", StringComparison.OrdinalIgnoreCase)
                || name.Contains("WebView2 Runtime", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Windows Desktop Runtime", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return File.GetAttributes(NativeFiles.Extended(path)).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static string? TryLoadIndirectString(string resourceRef)
    {
        var sb = new StringBuilder(512);
        return SHLoadIndirectString(resourceRef, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);
}
