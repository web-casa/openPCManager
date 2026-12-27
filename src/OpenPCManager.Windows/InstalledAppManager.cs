using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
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
public sealed class InstalledAppManager : IInstalledAppReader, IUninstallLauncher
{
    private const string UninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string WowUninstallSubKey = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string InboxAppsSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\InboxApplications";
    private const string UserPackagesSubKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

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

                    var id = UninstallPolicy.MakeId(scope, childName);
                    list.Add(new InstalledSoftware(
                        id, displayName, publisher, version, AppInstallKind.Desktop, scope,
                        estimatedKb * 1024L, installDate,
                        string.IsNullOrWhiteSpace(installLocation) ? null : installLocation,
                        uninstallCmd, PackageFullName: null, isProtected,
                        RegistryKeyName: childName,
                        QuietUninstallCommand: string.IsNullOrWhiteSpace(quietUninstallCmd) ? null : quietUninstallCmd,
                        HelpLink: string.IsNullOrWhiteSpace(helpLink) ? null : helpLink));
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

                    var (isFrameworkOrResource, isNonRemovable, manifestDisplayName, manifestPublisher) = ParseManifest(canonManifest);
                    if (isFrameworkOrResource)
                    {
                        continue;
                    }

                    var rawName = key?.GetValue("DisplayName") as string;
                    var resolvedName = ResolveDisplayName(rawName, manifestDisplayName, pkgFullName);
                    var resolvedPublisher = ResolvePublisher(manifestPublisher, pkgFullName);
                    var version = ParseStoreVersion(pkgFullName);
                    var id = UninstallPolicy.MakeId(AppRegistryScope.StoreCurrentUser, pkgFullName);
                    list.Add(new InstalledSoftware(
                        id, resolvedName, resolvedPublisher, version, AppInstallKind.Store,
                        AppRegistryScope.StoreCurrentUser, EstimatedBytes: 0, InstalledOn: null,
                        InstallLocation: fullRoot, UninstallCommand: null,
                        PackageFullName: pkgFullName, IsProtected: isNonRemovable,
                        RegistryKeyName: pkgFullName));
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

    private static (bool Skip, bool NonRemovable, string DisplayName, string Publisher) ParseManifest(string path)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(path, settings);
            var doc = XDocument.Load(reader);
            var root = doc.Root;
            if (root is null)
            {
                return (true, true, "", "");
            }

            var props = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
            var framework = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "Framework")?.Value;
            var resourcePkg = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "ResourcePackage")?.Value;
            var nonRemovableAttr = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "NonRemovable")?.Value;
            if (string.Equals(framework, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(resourcePkg, "true", StringComparison.OrdinalIgnoreCase))
            {
                return (true, true, "", "");
            }

            var displayName = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value ?? "";
            var publisher = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "PublisherDisplayName")?.Value ?? "";
            var nonRemovable = string.Equals(nonRemovableAttr, "true", StringComparison.OrdinalIgnoreCase);
            return (false, nonRemovable, displayName, publisher);
        }
        catch
        {
            return (true, true, "", "");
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
