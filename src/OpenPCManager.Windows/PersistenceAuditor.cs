using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Win32;
using OpenPCManager.Core.Security;

namespace OpenPCManager.Windows;

/// <summary>
/// 100% read-only auditor for common Windows persistence surfaces:
/// IFEO <c>Debugger</c> registry entries, non-Microsoft Root CA certificates (metadata only),
/// and browser extension <c>manifest.json</c> files (reparse-point safe).
/// </summary>
public sealed class PersistenceAuditor : IPersistenceAuditor
{
    private const string IfeoSubKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    private const int MaxIfeoSubKeys = 2000;
    private const int MaxManifestBytes = 512 * 1024;
    private const int MaxPermissionsPerExtension = 64;
    private const int MaxExtensionsHardCap = 2000;

    private readonly TimeProvider _clock;

    public PersistenceAuditor(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    public Task<PersistenceAuditSnapshot> AuditAsync(int maxExtensions = 500, CancellationToken cancel = default) =>
        Task.Run(() => AuditCore(maxExtensions, cancel), cancel);

    private PersistenceAuditSnapshot AuditCore(int maxExtensions, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var now = _clock.GetUtcNow();
        var extCap = Math.Clamp(maxExtensions, 0, MaxExtensionsHardCap);

        var (ifeoEntries, ifeoReadable) = ReadIfeoEntries(cancel);
        cancel.ThrowIfCancellationRequested();

        var (rootCerts, certsReadable) = ReadNonMicrosoftRootCerts(now, cancel);
        cancel.ThrowIfCancellationRequested();

        var truncated = false;
        var (extensions, extReadable) = ReadBrowserExtensions(extCap, ref truncated, cancel);

        return new PersistenceAuditSnapshot(
            ReadAtUtc: now,
            IfeoEntries: ifeoEntries,
            IfeoReadable: ifeoReadable,
            RootCertificates: rootCerts,
            RootCertificatesReadable: certsReadable,
            BrowserExtensions: extensions,
            BrowserExtensionsReadable: extReadable,
            ExtensionsTruncated: truncated);
    }

    private static (IReadOnlyList<IfeoEntry> Entries, bool Readable) ReadIfeoEntries(CancellationToken cancel)
    {
        var results = new List<IfeoEntry>();
        var anyReadable = false;

        anyReadable |= ReadIfeoView(RegistryView.Registry64, isWow6432: false, results, cancel);
        if (Environment.Is64BitOperatingSystem)
        {
            anyReadable |= ReadIfeoView(RegistryView.Registry32, isWow6432: true, results, cancel);
        }

        var ordered = results
            .OrderBy(e => e.ExecutableName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.IsWow6432)
            .ToList();

        return (ordered, anyReadable);
    }

    private static bool ReadIfeoView(RegistryView view, bool isWow6432, List<IfeoEntry> target, CancellationToken cancel)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var ifeoKey = baseKey.OpenSubKey(IfeoSubKeyPath, writable: false);
            if (ifeoKey is null)
            {
                return false;
            }

            var subKeyNames = ifeoKey.GetSubKeyNames();
            var limit = Math.Min(subKeyNames.Length, MaxIfeoSubKeys);
            var prefix = isWow6432
                ? @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\"
                : @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\";

            for (var i = 0; i < limit; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var subName = subKeyNames[i];
                try
                {
                    using var sub = ifeoKey.OpenSubKey(subName, writable: false);
                    var debugger = sub?.GetValue("Debugger", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (!string.IsNullOrWhiteSpace(debugger))
                    {
                        target.Add(new IfeoEntry(subName, debugger.Trim(), isWow6432, prefix + subName));
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
                {
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return false;
        }
    }

    private static (IReadOnlyList<RootCertAuditEntry> Certs, bool Readable) ReadNonMicrosoftRootCerts(
        DateTimeOffset nowUtc,
        CancellationToken cancel)
    {
        var results = new List<RootCertAuditEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var anyReadable = false;

        anyReadable |= ReadRootStore(StoreLocation.LocalMachine, "LocalMachine", nowUtc, seen, results, cancel);
        anyReadable |= ReadRootStore(StoreLocation.CurrentUser, "CurrentUser", nowUtc, seen, results, cancel);

        var ordered = results
            .OrderByDescending(c => c.IsSelfSigned)
            .ThenBy(c => c.StoreLocation, StringComparer.Ordinal)
            .ThenBy(c => c.Subject, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return (ordered, anyReadable);
    }

    private static bool ReadRootStore(
        StoreLocation location,
        string locationLabel,
        DateTimeOffset nowUtc,
        HashSet<string> seen,
        List<RootCertAuditEntry> target,
        CancellationToken cancel)
    {
        try
        {
            using var store = new X509Store(StoreName.Root, location);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var certs = store.Certificates;
            foreach (var cert in certs)
            {
                using (cert)
                {
                    cancel.ThrowIfCancellationRequested();
                    var thumbprint = cert.Thumbprint ?? string.Empty;
                    var dedupKey = locationLabel + "|" + thumbprint;
                    if (!seen.Add(dedupKey))
                    {
                        continue;
                    }

                    var subject = cert.Subject ?? string.Empty;
                    var issuer = cert.Issuer ?? string.Empty;
                    // Never trust spoofable DN text alone to suppress a Root CA from audit; report all
                    // certs honestly with self-signed/expired metadata instead of skipping by subject/issuer string.
                    var isSelfSigned = string.Equals(subject, issuer, StringComparison.OrdinalIgnoreCase);
                    var notBeforeUtc = new DateTimeOffset(cert.NotBefore.ToUniversalTime(), TimeSpan.Zero);
                    var notAfterUtc = new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero);
                    var isExpired = nowUtc > notAfterUtc;

                    // Metadata only: never export private keys or call cert.Export().
                    target.Add(new RootCertAuditEntry(
                        StoreLocation: locationLabel,
                        Subject: subject,
                        Issuer: issuer,
                        Thumbprint: thumbprint,
                        FriendlyName: cert.FriendlyName ?? string.Empty,
                        NotBeforeUtc: notBeforeUtc,
                        NotAfterUtc: notAfterUtc,
                        IsSelfSigned: isSelfSigned,
                        IsExpired: isExpired,
                        IsMicrosoftIssued: false));
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool IsMicrosoftCertificate(string? issuer, string? subject) =>
        IsMicrosoftDistinguishedName(issuer) || IsMicrosoftDistinguishedName(subject);

    private static bool IsMicrosoftDistinguishedName(string? dn)
    {
        if (string.IsNullOrWhiteSpace(dn))
        {
            return false;
        }

        // Parse RDN segments separated by unquoted commas so substrings like "notmicrosoft.com" do not match.
        foreach (var rawPart in SplitDnSegments(dn))
        {
            var part = rawPart.Trim();
            var eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1)
            {
                continue;
            }

            var key = part[..eq].Trim();
            var value = part[(eq + 1)..].Trim().Trim('"');

            if (key.Equals("O", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Equals("Microsoft Corporation", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (key.Equals("CN", StringComparison.OrdinalIgnoreCase)
                || key.Equals("OU", StringComparison.OrdinalIgnoreCase))
            {
                if (value.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static IEnumerable<string> SplitDnSegments(string dn)
    {
        var start = 0;
        var inQuotes = false;
        for (var i = 0; i < dn.Length; i++)
        {
            var c = dn[i];
            if (c == '"' && (i == 0 || dn[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
            }
            else if (c == ',' && !inQuotes)
            {
                yield return dn[start..i];
                start = i + 1;
            }
        }

        if (start < dn.Length)
        {
            yield return dn[start..];
        }
    }

    private static (IReadOnlyList<BrowserExtensionEntry> Extensions, bool Readable) ReadBrowserExtensions(
        int maxExtensions,
        ref bool truncated,
        CancellationToken cancel)
    {
        var list = new List<BrowserExtensionEntry>();
        if (maxExtensions <= 0)
        {
            return (list, true);
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var readable = true;
        foreach (var (browser, root) in new[]
        {
            ("Chrome", Path.Combine(localAppData, "Google", "Chrome", "User Data")),
            ("Edge", Path.Combine(localAppData, "Microsoft", "Edge", "User Data")),
            ("Brave", Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data")),
        })
        {
            cancel.ThrowIfCancellationRequested();
            if (list.Count >= maxExtensions)
            {
                truncated = true;
                break;
            }

            try
            {
                var remaining = maxExtensions - list.Count;
                var found = ScanChromiumUserDataRoot(browser, root, remaining, ref truncated, cancel);
                list.AddRange(found);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                readable = false;
            }
        }

        if (list.Count < maxExtensions)
        {
            try
            {
                var firefoxRoot = Path.Combine(appData, "Mozilla", "Firefox", "Profiles");
                var remaining = maxExtensions - list.Count;
                var found = ScanFirefoxProfilesRoot(firefoxRoot, remaining, ref truncated, cancel);
                list.AddRange(found);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                readable = false;
            }
        }

        return (list, readable);
    }

    internal static IReadOnlyList<BrowserExtensionEntry> ScanChromiumUserDataRoot(
        string browser,
        string userDataRoot,
        int maxCount,
        ref bool truncated,
        CancellationToken cancel)
    {
        var results = new List<BrowserExtensionEntry>();
        if (maxCount <= 0 || string.IsNullOrWhiteSpace(userDataRoot) || !Directory.Exists(userDataRoot) || IsReparsePoint(userDataRoot))
        {
            return results;
        }

        List<string> profileDirs;
        try
        {
            profileDirs = Directory.EnumerateDirectories(userDataRoot, "*", new EnumerationOptions { IgnoreInaccessible = true }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return results;
        }

        foreach (var profileDir in profileDirs)
        {
            cancel.ThrowIfCancellationRequested();
            if (IsReparsePoint(profileDir))
            {
                continue;
            }

            var profileName = Path.GetFileName(profileDir);
            if (!IsChromiumProfileDirectoryName(profileName))
            {
                continue;
            }

            var extensionsDir = Path.Combine(profileDir, "Extensions");
            if (!Directory.Exists(extensionsDir) || IsReparsePoint(extensionsDir))
            {
                continue;
            }

            IEnumerable<string> extDirs;
            try
            {
                extDirs = Directory.EnumerateDirectories(extensionsDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                continue;
            }

            foreach (var extDir in extDirs)
            {
                cancel.ThrowIfCancellationRequested();
                if (IsReparsePoint(extDir))
                {
                    continue;
                }

                var extId = Path.GetFileName(extDir);
                IEnumerable<string> versionDirs;
                try
                {
                    versionDirs = Directory.EnumerateDirectories(extDir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                {
                    continue;
                }

                foreach (var versionDir in versionDirs)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (IsReparsePoint(versionDir))
                    {
                        continue;
                    }

                    var manifestPath = Path.Combine(versionDir, "manifest.json");
                    if (!File.Exists(manifestPath) || IsReparsePoint(manifestPath))
                    {
                        continue;
                    }

                    if (results.Count >= maxCount)
                    {
                        truncated = true;
                        return results;
                    }

                    var entry = ParseManifestFile(browser, profileName, extId, Path.GetFileName(versionDir), manifestPath);
                    if (entry is not null)
                    {
                        results.Add(entry);
                    }
                }
            }
        }

        return results;
    }

    internal static IReadOnlyList<BrowserExtensionEntry> ScanFirefoxProfilesRoot(
        string profilesRoot,
        int maxCount,
        ref bool truncated,
        CancellationToken cancel)
    {
        var results = new List<BrowserExtensionEntry>();
        if (maxCount <= 0 || string.IsNullOrWhiteSpace(profilesRoot) || !Directory.Exists(profilesRoot) || IsReparsePoint(profilesRoot))
        {
            return results;
        }

        IEnumerable<string> profileDirs;
        try
        {
            profileDirs = Directory.EnumerateDirectories(profilesRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return results;
        }

        foreach (var profileDir in profileDirs)
        {
            cancel.ThrowIfCancellationRequested();
            if (IsReparsePoint(profileDir))
            {
                continue;
            }

            var profileName = Path.GetFileName(profileDir);
            var extRoot = Path.Combine(profileDir, "extensions");
            if (!Directory.Exists(extRoot) || IsReparsePoint(extRoot))
            {
                continue;
            }

            IEnumerable<string> extDirs;
            try
            {
                extDirs = Directory.EnumerateDirectories(extRoot);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                continue;
            }

            foreach (var extDir in extDirs)
            {
                cancel.ThrowIfCancellationRequested();
                if (IsReparsePoint(extDir))
                {
                    continue;
                }

                // Read manifest.json only (do not unpack .xpi archives).
                var manifestPath = Path.Combine(extDir, "manifest.json");
                if (!File.Exists(manifestPath) || IsReparsePoint(manifestPath))
                {
                    continue;
                }

                if (results.Count >= maxCount)
                {
                    truncated = true;
                    return results;
                }

                var extId = Path.GetFileName(extDir);
                var entry = ParseManifestFile("Firefox", profileName, extId, string.Empty, manifestPath);
                if (entry is not null)
                {
                    results.Add(entry);
                }
            }
        }

        return results;
    }

    internal static BrowserExtensionEntry? ParseManifestFile(
        string browser,
        string profileName,
        string extensionId,
        string versionFallback,
        string manifestPath)
    {
        try
        {
            if (IsReparsePoint(manifestPath))
            {
                return null;
            }

            var info = new FileInfo(manifestPath);
            if (!info.Exists || info.Length == 0 || info.Length > MaxManifestBytes)
            {
                return null;
            }

            using var stream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var name = TryGetString(root, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                name = extensionId;
            }

            var version = TryGetString(root, "version");
            if (string.IsNullOrWhiteSpace(version))
            {
                version = versionFallback;
            }

            var manifestVersion = 0;
            if (root.TryGetProperty("manifest_version", out var mvProp) && mvProp.ValueKind == JsonValueKind.Number)
            {
                mvProp.TryGetInt32(out manifestVersion);
            }

            var permissions = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AppendStringArray(root, "permissions", seen, permissions);
            AppendStringArray(root, "host_permissions", seen, permissions);

            return new BrowserExtensionEntry(
                Browser: browser,
                ProfileName: profileName,
                ExtensionId: extensionId,
                Version: version,
                Name: name,
                Permissions: permissions,
                ManifestPath: manifestPath,
                IsManifestV2: manifestVersion == 2);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException)
        {
            return null;
        }
    }

    private static void AppendStringArray(
        JsonElement root,
        string propertyName,
        HashSet<string> seen,
        List<string> target)
    {
        if (!root.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in prop.EnumerateArray())
        {
            if (target.Count >= MaxPermissionsPerExtension)
            {
                break;
            }

            if (item.ValueKind == JsonValueKind.String)
            {
                var value = item.GetString()?.Trim();
                if (!string.IsNullOrEmpty(value) && seen.Add(value))
                {
                    target.Add(value);
                }
            }
        }
    }

    private static string? TryGetString(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()?.Trim()
            : null;

    private static bool IsChromiumProfileDirectoryName(string name) =>
        name.Equals("Default", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase);

    private static bool IsReparsePoint(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }
}
