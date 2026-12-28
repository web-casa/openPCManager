using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenPCManager.Core.Scan;

public sealed record CustomCacheRuleValidationResult(
    bool IsValid,
    string? NormalizedPath,
    string? RejectCode,
    string? Message)
{
    public static CustomCacheRuleValidationResult Ok(string normalizedPath) =>
        new(true, normalizedPath, null, null);

    public static CustomCacheRuleValidationResult Reject(string code, string message) =>
        new(false, null, code, message);
}

public sealed record CustomCacheRuleEntry(
    string Id,
    string DisplayName,
    string FolderPath,
    bool Enabled = true,
    int MinAgeDays = 0,
    DateTimeOffset? CreatedAt = null);

public enum CustomCacheRuleStoreStatus
{
    Ok,
    Missing,
    Corrupt,
    IoError,
}

public sealed record CustomCacheRuleLoadResult(
    CustomCacheRuleStoreStatus Status,
    IReadOnlyList<CustomCacheRuleEntry> Entries,
    string? ErrorMessage = null);

public sealed record CustomCacheRuleEnvironment(
    string SystemRoot,
    string ProgramFiles,
    string ProgramFilesX86,
    string ProgramData,
    string UserProfile,
    string LocalAppData,
    string AppData,
    IReadOnlyList<string>? AdditionalBlockedRoots = null)
{
    public static CustomCacheRuleEnvironment Current() => new(
        SystemRoot: Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        ProgramFiles: Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        ProgramFilesX86: Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        ProgramData: Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        UserProfile: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        LocalAppData: Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        AppData: Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
}

/// <summary>
/// Strict fail-closed validator for user-added custom cache cleanup folders.
/// Refuses system roots, user personal libraries, VCS/secret directories, browser profiles,
/// cookies/login stores, UNC/device paths, reparse points, and relative paths; allows only
/// explicit safe cache-like subpaths.
/// </summary>
public static class CustomCacheRulePolicy
{
    private static readonly string[] PersonalLibraryNames =
    [
        "Documents",
        "Desktop",
        "Pictures",
        "Music",
        "Videos",
        "Downloads",
        "OneDrive",
        "Contacts",
        "Favorites",
        "Links",
        "Saved Games",
        "Searches",
    ];

    private static readonly HashSet<string> BlockedSystemTopLevelNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$RECYCLE.BIN",
        "System Volume Information",
        "Recovery",
        "Config.Msi",
        "Boot",
        "EFI",
        "PerfLogs",
    };

    private static readonly HashSet<string> SecretAndVcsSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".ssh",
        ".gnupg",
        ".gpg",
        ".aws",
        ".azure",
        ".kube",
        ".docker",
        ".password-store",
    };

    private static readonly HashSet<string> BrowserSensitiveSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cookies",
        "Login Data",
        "Web Data",
        "Passwords",
        "Keychains",
        "Local State",
        "Sessions",
        "Session Storage",
        "IndexedDB",
        "Local Storage",
        "Sync Data",
        "Bookmarks",
        "History",
        "Credentials",
        "Credential",
        "Vault",
        "Wallets",
        "Wallet",
    };

    private static readonly string[] BrowserProfileRelativePrefixes =
    [
        @"Google\Chrome\User Data",
        @"Google\Chrome Beta\User Data",
        @"Google\Chrome SxS\User Data",
        @"Microsoft\Edge\User Data",
        @"Microsoft\Edge Beta\User Data",
        @"Microsoft\Edge Dev\User Data",
        @"BraveSoftware\Brave-Browser\User Data",
        @"Vivaldi\User Data",
        @"Chromium\User Data",
        @"Arc\User Data",
        @"Opera Software",
        @"Mozilla\Firefox\Profiles",
        @"Microsoft\Credentials",
        @"Microsoft\Protect",
        @"Microsoft\Crypto",
        @"Microsoft\Vault",
    ];

    private static readonly HashSet<string> DosDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly HashSet<string> SafeCacheSegmentNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cache",
        "caches",
        ".cache",
        "_cacache",
        "cacheddata",
        "code cache",
        "gpucache",
        "shadercache",
        "shader cache",
        "dawncache",
        "grshadercache",
        "tmp",
        "temp",
        "logs",
        "log",
        "crashdumps",
        "diagoutputdir",
        "thumbnailcache",
        "thumbnails",
        "httpcache",
        "imagecache",
        "mediacache",
        "fontcache",
        "webcache",
        "cache2",
        "cachestorage",
        "pycache",
        "__pycache__",
        "buildcache",
    };

    private static readonly string[] SafeCacheSuffixes =
    [
        "-cache",
        "_cache",
        ".cache",
        "-caches",
        "_caches",
        "-logs",
        "_logs",
        "-tmp",
        "_tmp",
        "-temp",
        "_temp",
    ];

    public static CustomCacheRuleValidationResult ValidateFolder(
        string? path,
        CustomCacheRuleEnvironment? environment = null,
        Func<string, bool>? isReparsePoint = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return CustomCacheRuleValidationResult.Reject("empty_path", "Folder path must not be empty.");
        }

        if (path.Any(char.IsControl))
        {
            return CustomCacheRuleValidationResult.Reject("control_character", "Folder path contains control characters.");
        }

        var trimmed = path.Trim();

        // Reject UNC, device, and extended-length prefixes (\\server\share, \\.\..., \\?\..., //...).
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return CustomCacheRuleValidationResult.Reject("unc_or_device_path", "UNC and device paths are not allowed.");
        }

        if (trimmed.IndexOfAny(['*', '?']) >= 0)
        {
            return CustomCacheRuleValidationResult.Reject("wildcard_path", "Wildcards are not allowed in custom cache rule paths.");
        }

        // Require an absolute drive-letter path (e.g. C:\...).
        if (trimmed.Length < 3
            || !char.IsAsciiLetter(trimmed[0])
            || trimmed[1] != ':'
            || trimmed[2] is not ('\\' or '/'))
        {
            return CustomCacheRuleValidationResult.Reject("relative_path", "Only absolute local drive paths are allowed.");
        }

        // Reject alternate data streams or embedded colons after the drive specifier.
        if (trimmed.IndexOf(':', 2) >= 0)
        {
            return CustomCacheRuleValidationResult.Reject("invalid_colon", "Alternate data streams and embedded colons are not allowed.");
        }

        var slashNormalized = trimmed.Replace('/', '\\');
        var rawSegments = slashNormalized[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in rawSegments)
        {
            if (segment == "..")
            {
                return CustomCacheRuleValidationResult.Reject("traversal_segment", "Parent directory traversal segments ('..') are not allowed.");
            }

            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                return CustomCacheRuleValidationResult.Reject("invalid_segment", $"Path segment '{segment}' cannot end with a dot or space.");
            }

            if (System.Text.RegularExpressions.Regex.IsMatch(segment, @"~\d+(\.|$)"))
            {
                return CustomCacheRuleValidationResult.Reject("short_name_alias", $"8.3 short-name segment '{segment}' is not allowed.");
            }

            if (IsDosDeviceName(segment))
            {
                return CustomCacheRuleValidationResult.Reject("device_name", $"Reserved DOS device name '{segment}' is not allowed.");
            }
        }

        string normalized;
        try
        {
            normalized = NormalizeLocalDrivePath(slashNormalized);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return CustomCacheRuleValidationResult.Reject("invalid_path", "Folder path is not valid.");
        }

        if (IsDriveRoot(normalized))
        {
            return CustomCacheRuleValidationResult.Reject("drive_root", "Drive roots are not allowed.");
        }

        // Check reparse points along the path and every ancestor before accepting.
        if (HasReparsePointOnChain(normalized, isReparsePoint ?? DefaultIsReparsePoint))
        {
            return CustomCacheRuleValidationResult.Reject("reparse_point", "Reparse points, junctions, and symbolic links are not allowed.");
        }

        var segments = normalized[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return CustomCacheRuleValidationResult.Reject("drive_root", "Drive roots are not allowed.");
        }

        if (BlockedSystemTopLevelNames.Contains(segments[0]))
        {
            return CustomCacheRuleValidationResult.Reject("system_folder", $"System folder '{segments[0]}' is not allowed.");
        }

        foreach (var segment in segments)
        {
            if (SecretAndVcsSegments.Contains(segment))
            {
                return CustomCacheRuleValidationResult.Reject("secret_or_vcs_dir", $"Directory '{segment}' is protected.");
            }

            if (BrowserSensitiveSegments.Contains(segment))
            {
                return CustomCacheRuleValidationResult.Reject("browser_sensitive_dir", $"Directory '{segment}' may hold credentials or browser state.");
            }
        }

        var env = environment ?? CustomCacheRuleEnvironment.Current();

        if (IsSameOrUnder(normalized, env.SystemRoot))
        {
            return CustomCacheRuleValidationResult.Reject("system_root", "Windows system directory is not allowed.");
        }

        if (IsSameOrUnder(normalized, env.ProgramFiles))
        {
            return CustomCacheRuleValidationResult.Reject("program_files", "Program Files directory is not allowed.");
        }

        if (IsSameOrUnder(normalized, env.ProgramFilesX86))
        {
            return CustomCacheRuleValidationResult.Reject("program_files_x86", "Program Files (x86) directory is not allowed.");
        }

        if (IsSameOrUnder(normalized, env.ProgramData))
        {
            return CustomCacheRuleValidationResult.Reject("program_data", "ProgramData directory is not allowed.");
        }

        if (env.AdditionalBlockedRoots is not null)
        {
            foreach (var blockedRoot in env.AdditionalBlockedRoots)
            {
                if (IsSameOrUnder(normalized, blockedRoot))
                {
                    return CustomCacheRuleValidationResult.Reject("blocked_root", "This folder is inside a blocked root.");
                }
            }
        }

        var normalizedProfile = TryNormalizeEnvPath(env.UserProfile);
        var normalizedLocalAppData = TryNormalizeEnvPath(env.LocalAppData);
        var normalizedAppData = TryNormalizeEnvPath(env.AppData);

        if (string.Equals(segments[0], "Users", StringComparison.OrdinalIgnoreCase) && segments.Length <= 2)
        {
            return CustomCacheRuleValidationResult.Reject("user_profile_root", "User profile root folders are not allowed.");
        }

        if (IsExactMatch(normalized, normalizedProfile)
            || IsExactMatch(normalized, normalizedLocalAppData)
            || IsExactMatch(normalized, normalizedAppData))
        {
            return CustomCacheRuleValidationResult.Reject("user_profile_root", "Profile and AppData roots are not allowed.");
        }

        // Personal libraries beneath the user profile.
        if (normalizedProfile is not null && IsUnder(normalized, normalizedProfile))
        {
            var rel = normalized[(normalizedProfile.Length + 1)..];
            var firstUserSeg = rel.Split('\\', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (firstUserSeg is not null && IsPersonalLibrarySegment(firstUserSeg))
            {
                return CustomCacheRuleValidationResult.Reject("personal_library", $"Personal folder '{firstUserSeg}' is not allowed.");
            }
        }

        // Browser profile directories and Windows credential vaults under AppData/LocalAppData.
        foreach (var appRoot in new[] { normalizedLocalAppData, normalizedAppData })
        {
            if (appRoot is null || !IsUnder(normalized, appRoot))
            {
                continue;
            }

            foreach (var browserPrefix in BrowserProfileRelativePrefixes)
            {
                var fullBlocked = NormalizeLocalDrivePath(appRoot + "\\" + browserPrefix);
                if (IsSameOrUnder(normalized, fullBlocked))
                {
                    return CustomCacheRuleValidationResult.Reject("browser_profile_dir", "Browser profile and credential directories are not allowed.");
                }
            }
        }

        // Require an explicit safe cache-like subpath at safe nesting depth.
        var (containerDepth, containerSegments) = ResolveContainer(
            normalized, segments, normalizedLocalAppData, normalizedAppData, normalizedProfile);

        if (containerDepth < 2)
        {
            return CustomCacheRuleValidationResult.Reject(
                "too_broad",
                "Custom cache folders must be nested at least two levels inside their root (for example AppName\\Cache).");
        }

        var hasSafeCacheSegment = false;
        for (var i = 1; i < containerSegments.Length; i++)
        {
            if (IsSafeCacheSegment(containerSegments[i]))
            {
                hasSafeCacheSegment = true;
                break;
            }
        }

        if (!hasSafeCacheSegment)
        {
            return CustomCacheRuleValidationResult.Reject(
                "not_cache_subpath",
                "Only explicit cache, log, or temp subpaths (for example Cache, Code Cache, GPUCache, logs, tmp) are allowed.");
        }

        return CustomCacheRuleValidationResult.Ok(normalized);
    }

    public static bool IsSafeCacheSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            return false;
        }

        var trimmed = segment.Trim();
        if (SafeCacheSegmentNames.Contains(trimmed))
        {
            return true;
        }

        foreach (var suffix in SafeCacheSuffixes)
        {
            if (trimmed.Length > suffix.Length && trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static (int Depth, string[] RelativeSegments) ResolveContainer(
        string normalized,
        string[] driveRelativeSegments,
        string? normalizedLocalAppData,
        string? normalizedAppData,
        string? normalizedProfile)
    {
        foreach (var root in new[] { normalizedLocalAppData, normalizedAppData, normalizedProfile })
        {
            if (root is not null && IsUnder(normalized, root))
            {
                var rel = normalized[(root.Length + 1)..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
                return (rel.Length, rel);
            }
        }

        return (driveRelativeSegments.Length, driveRelativeSegments);
    }

    private static bool IsPersonalLibrarySegment(string segment)
    {
        foreach (var name in PersonalLibraryNames)
        {
            if (string.Equals(segment, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return segment.StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDosDeviceName(string segment)
    {
        var baseName = segment.Split('.')[0].TrimEnd(' ');
        return DosDeviceNames.Contains(baseName);
    }

    private static bool HasReparsePointOnChain(string normalized, Func<string, bool> isReparsePoint)
    {
        var current = normalized;
        while (current.Length >= 3)
        {
            if (isReparsePoint(current))
            {
                return true;
            }

            if (IsDriveRoot(current))
            {
                break;
            }

            var lastSep = current.LastIndexOf('\\');
            if (lastSep <= 2)
            {
                current = current[..3];
            }
            else
            {
                current = current[..lastSep];
            }
        }

        return false;
    }

    private static bool DefaultIsReparsePoint(string path)
    {
        try
        {
            if (!Directory.Exists(path) && !File.Exists(path))
            {
                return false;
            }

            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException)
        {
            // Fail closed if attributes cannot be read on an existing path.
            return Directory.Exists(path) || File.Exists(path);
        }
    }

    private static string NormalizeLocalDrivePath(string path)
    {
        var full = Path.GetFullPath(path);
        var drive = char.ToUpperInvariant(full[0]);
        var rest = full.Length > 2 ? full[2..] : "\\";
        var normalized = drive + ":" + rest;
        if (IsDriveRoot(normalized))
        {
            return drive + ":\\";
        }

        return normalized.TrimEnd('\\');
    }

    private static string? TryNormalizeEnvPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)
            || raw.StartsWith(@"\\", StringComparison.Ordinal)
            || raw.Length < 3
            || !char.IsAsciiLetter(raw[0])
            || raw[1] != ':')
        {
            return null;
        }

        try
        {
            return NormalizeLocalDrivePath(raw.Trim().Replace('/', '\\'));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsDriveRoot(string path) =>
        path.Length == 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    private static bool IsExactMatch(string path, string? target) =>
        target is not null && string.Equals(path, target, StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string path, string? root)
    {
        if (root is null)
        {
            return false;
        }

        var prefix = root.EndsWith('\\') ? root : root + "\\";
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameOrUnder(string path, string? rawRoot)
    {
        var root = TryNormalizeEnvPath(rawRoot);
        if (root is null)
        {
            return false;
        }

        return IsExactMatch(path, root) || IsUnder(path, root);
    }
}

/// <summary>
/// Strict JSON store for custom cache rules with atomic temp-file replacement.
/// Fails closed on corrupt files: refuses to load partial data and refuses to overwrite a corrupt file on save.
/// </summary>
public sealed class CustomCacheRuleStore(
    string path,
    CustomCacheRuleEnvironment? environment = null,
    Func<string, bool>? isReparsePoint = null)
{
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed record StoreDocument(int Version, List<CustomCacheRuleEntry>? Rules);

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager", "custom-cache-rules.json");

    public CustomCacheRuleLoadResult Load()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return new(CustomCacheRuleStoreStatus.IoError, [], "Store path is empty.");
            }

            if (!File.Exists(path))
            {
                return new(CustomCacheRuleStoreStatus.Missing, []);
            }

            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                return new(CustomCacheRuleStoreStatus.Corrupt, [], "Store file must not be a reparse point.");
            }

            var json = File.ReadAllText(path);
            var doc = JsonSerializer.Deserialize<StoreDocument>(json, JsonOptions);
            if (doc is null || doc.Version != CurrentVersion || doc.Rules is null)
            {
                return new(CustomCacheRuleStoreStatus.Corrupt, [], "Custom cache rules file has an invalid schema or version.");
            }

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var entries = new List<CustomCacheRuleEntry>(doc.Rules.Count);

            foreach (var entry in doc.Rules)
            {
                if (!IsValidEntry(entry))
                {
                    return new(CustomCacheRuleStoreStatus.Corrupt, [], "Custom cache rules file contains an invalid entry.");
                }

                if (!seenIds.Add(entry.Id.Trim()))
                {
                    return new(CustomCacheRuleStoreStatus.Corrupt, [], $"Duplicate custom cache rule id '{entry.Id}'.");
                }

                var validation = CustomCacheRulePolicy.ValidateFolder(entry.FolderPath, environment, isReparsePoint);
                if (!validation.IsValid)
                {
                    return new(CustomCacheRuleStoreStatus.Corrupt, [], $"Stored rule '{entry.Id}' failed policy validation: {validation.RejectCode}.");
                }

                entries.Add(entry with { FolderPath = validation.NormalizedPath! });
            }

            return new(CustomCacheRuleStoreStatus.Ok, entries);
        }
        catch (JsonException e)
        {
            return new(CustomCacheRuleStoreStatus.Corrupt, [], $"Custom cache rules file is corrupt JSON: {e.Message}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new(CustomCacheRuleStoreStatus.IoError, [], e.Message);
        }
    }

    public bool Save(IReadOnlyList<CustomCacheRuleEntry> entries) =>
        TrySave(entries, out _);

    public bool TrySave(IReadOnlyList<CustomCacheRuleEntry> entries, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(entries);
        errorMessage = null;

        // Fail closed: never clobber an existing corrupt or unreadable store file.
        var existing = Load();
        if (existing.Status is CustomCacheRuleStoreStatus.Corrupt or CustomCacheRuleStoreStatus.IoError)
        {
            errorMessage = existing.ErrorMessage ?? "Refusing to overwrite a corrupt or unreadable custom cache rules file.";
            return false;
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedEntries = new List<CustomCacheRuleEntry>(entries.Count);

        foreach (var entry in entries)
        {
            if (!IsValidEntry(entry))
            {
                errorMessage = "One or more custom cache rules are invalid.";
                return false;
            }

            if (!seenIds.Add(entry.Id.Trim()))
            {
                errorMessage = $"Duplicate custom cache rule id '{entry.Id}'.";
                return false;
            }

            var validation = CustomCacheRulePolicy.ValidateFolder(entry.FolderPath, environment, isReparsePoint);
            if (!validation.IsValid)
            {
                errorMessage = $"Rule '{entry.Id}' rejected ({validation.RejectCode}): {validation.Message}";
                return false;
            }

            normalizedEntries.Add(entry with
            {
                Id = entry.Id.Trim(),
                DisplayName = entry.DisplayName.Trim(),
                FolderPath = validation.NormalizedPath!,
            });
        }

        string? temp = null;
        var moved = false;
        try
        {
            var fullPath = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(fullPath)!;
            Directory.CreateDirectory(dir);

            var tempPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            temp = tempPath;
            var doc = new StoreDocument(CurrentVersion, normalizedEntries);
            File.WriteAllText(tempPath, JsonSerializer.Serialize(doc, JsonOptions));

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, fullPath, overwrite: true);
                    moved = true;
                    return true;
                }
                catch (Exception e) when (attempt < 10 && e is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            errorMessage = e.Message;
            return false;
        }
        finally
        {
            if (!moved && temp is not null)
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public static bool IsValidEntry(CustomCacheRuleEntry? entry) =>
        entry is not null
        && !string.IsNullOrWhiteSpace(entry.Id)
        && !string.IsNullOrWhiteSpace(entry.DisplayName)
        && !string.IsNullOrWhiteSpace(entry.FolderPath)
        && entry.MinAgeDays >= 0
        && !entry.Id.Any(char.IsControl)
        && !entry.DisplayName.Any(char.IsControl)
        && !entry.FolderPath.Contains('\0');
}
