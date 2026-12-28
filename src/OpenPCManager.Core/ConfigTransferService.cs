using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Popups;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Theming;

namespace OpenPCManager.Core;

/// <summary>
/// Pure versioned configuration export/import service with strict validation, size limits,
/// user-profile path redaction, and safe atomic file saving. Never touches the registry or
/// unapproved system paths.
/// </summary>
public static partial class ConfigTransferService
{
    public const int DefaultMaxBytes = 2_097_152;
    public const int MaxPopupRules = 1_000;
    public const int MaxCleanupExclusions = 1_000;
    public const int MaxHistorySamples = HardwareHistoryStore.DefaultMaxSamples;
    public const int MaxAppVersionLength = 64;
    public const string DefaultAppVersion = "0.4.0";

    public const string RedactedUserProfileBackslash = @"C:\Users\<user>";
    public const string RedactedUserProfileSlash = "C:/Users/<user>";
    public const string RedactedUserNameToken = "<user>";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly HashSet<string> ReservedDosNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        MaxDepth = 16,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public static ConfigBundle BuildBundle(
        AppSettings settings,
        IReadOnlyList<PopupBlockRule>? popupRules = null,
        IReadOnlyList<CleanupExclusionEntry>? cleanupExclusions = null,
        IReadOnlyList<HardwareHistorySample>? hardwareHistory = null,
        ConfigExportOptions? options = null,
        string? appVersion = null,
        DateTimeOffset? exportedAtUtc = null,
        string? userName = null,
        string? userProfilePath = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var effectiveOptions = options ?? new ConfigExportOptions();
        var redact = effectiveOptions.RedactPaths;

        var exportedSettings = ExportedSettings.FromAppSettings(settings);

        var exportedRules = new List<PopupRuleExportEntry>();
        if (popupRules is not null)
        {
            var seenRuleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in popupRules)
            {
                if (!IsSafePopupRuleForTransfer(rule.Id, rule.ImageName, rule.ExecutablePath, rule.WindowClass, out _))
                {
                    continue;
                }

                if (!seenRuleIds.Add(rule.Id))
                {
                    continue;
                }

                var exePath = redact
                    ? RedactPath(rule.ExecutablePath, userProfilePath, userName)
                    : rule.ExecutablePath.Trim();
                var imageName = redact
                    ? RedactText(rule.ImageName.Trim(), userProfilePath, userName)
                    : rule.ImageName.Trim();
                var windowClass = rule.WindowClass is null
                    ? null
                    : redact
                        ? RedactText(rule.WindowClass.Trim(), userProfilePath, userName)
                        : rule.WindowClass.Trim();

                exportedRules.Add(new PopupRuleExportEntry(
                    Id: rule.Id,
                    ImageName: imageName,
                    ExecutablePath: exePath,
                    WindowClass: windowClass,
                    Enabled: rule.Enabled,
                    CreatedAt: rule.CreatedAt.ToUniversalTime()));

                if (exportedRules.Count >= MaxPopupRules)
                {
                    break;
                }
            }
        }

        var exportedExclusions = new List<CleanupExclusionEntry>();
        if (cleanupExclusions is not null)
        {
            var seenExclusionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in cleanupExclusions)
            {
                if (!IsSafeExclusionForTransfer(entry, out _))
                {
                    continue;
                }

                if (!seenExclusionIds.Add(entry.Id))
                {
                    continue;
                }

                var pattern = IsPathExclusionKind(entry.Kind) && redact
                    ? RedactPath(entry.Pattern, userProfilePath, userName)
                    : entry.Pattern.Trim();
                var note = entry.Note is null
                    ? null
                    : redact
                        ? RedactText(entry.Note, userProfilePath, userName)
                        : entry.Note;

                exportedExclusions.Add(new CleanupExclusionEntry(
                    Id: entry.Id.Trim(),
                    Kind: entry.Kind,
                    Pattern: pattern,
                    Enabled: entry.Enabled,
                    Note: note,
                    CreatedAt: entry.CreatedAt?.ToUniversalTime()));

                if (exportedExclusions.Count >= MaxCleanupExclusions)
                {
                    break;
                }
            }
        }

        IReadOnlyList<HardwareHistorySample>? exportedHistory = null;
        if (effectiveOptions.IncludeHistory && hardwareHistory is not null)
        {
            exportedHistory = HardwareHistoryStore.NormalizeAndCap(hardwareHistory, MaxHistorySamples);
        }

        var resolvedVersion = string.IsNullOrWhiteSpace(appVersion)
            ? GetDefaultAppVersion()
            : appVersion.Trim();
        if (resolvedVersion.Length > MaxAppVersionLength)
        {
            resolvedVersion = resolvedVersion[..MaxAppVersionLength];
        }

        return new ConfigBundle(
            SchemaVersion: ConfigBundle.CurrentSchemaVersion,
            ExportedAtUtc: (exportedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            AppVersion: resolvedVersion,
            Settings: exportedSettings,
            PopupRules: exportedRules,
            CleanupExclusions: exportedExclusions,
            HardwareHistory: exportedHistory);
    }

    public static string ExportToJson(ConfigBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return JsonSerializer.Serialize(bundle, WriteJsonOptions);
    }

    /// <summary>
    /// Atomically writes <paramref name="bundle"/> as UTF-8 JSON (temp file + flush-to-disk + move).
    /// Refuses UNC, device, reserved DOS device, and non-local paths without touching the filesystem.
    /// </summary>
    public static bool SaveToFileAtomic(string path, ConfigBundle bundle) =>
        SaveToFileAtomic(path, bundle, out _);

    /// <summary>
    /// Atomically writes <paramref name="bundle"/> as UTF-8 JSON and reports an error message on failure.
    /// </summary>
    public static bool SaveToFileAtomic(string path, ConfigBundle bundle, out string? error)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        error = null;

        if (!TryValidateLocalExportPath(path, out var fullPath, out error))
        {
            return false;
        }

        string? tempPath = null;
        var moved = false;
        try
        {
            var dir = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrWhiteSpace(dir))
            {
                error = "Export path must include a valid parent directory.";
                return false;
            }

            Directory.CreateDirectory(dir);
            var json = ExportToJson(bundle);
            var bytes = Utf8NoBom.GetBytes(json);

            tempPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = e.Message;
            return false;
        }
        finally
        {
            if (!moved && tempPath is not null)
            {
                TryDeleteQuietly(tempPath);
            }
        }
    }

    public static bool TryValidateLocalExportPath(string? path, out string fullPath, out string? error)
    {
        fullPath = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0') || path.Any(static c => c < ' '))
        {
            error = "Export path is empty or contains invalid characters.";
            return false;
        }

        var trimmed = path.Trim();
        if (IsUncOrDevicePath(trimmed))
        {
            error = "UNC and device paths are not permitted for configuration export.";
            return false;
        }

        if (!IsDriveQualifiedLocalPath(trimmed))
        {
            error = "Export path must be a local drive-qualified absolute path.";
            return false;
        }

        if (HasReservedDosDeviceSegment(trimmed))
        {
            error = "Reserved Windows device names are not permitted in the export path.";
            return false;
        }

        try
        {
            var resolved = Path.GetFullPath(trimmed);
            if (IsUncOrDevicePath(resolved) || !IsDriveQualifiedLocalPath(resolved) || HasReservedDosDeviceSegment(resolved))
            {
                error = "Resolved export path is not a safe local file path.";
                return false;
            }

            fullPath = resolved;
            return true;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = e.Message;
            return false;
        }
    }

    /// <summary>
    /// Strictly validates size, JSON structure, schema version, unknown properties, and per-entry safety.
    /// Returns a failed <see cref="ConfigParseResult"/> on schema/size/syntax/security violations.
    /// </summary>
    public static ConfigParseResult ParseAndValidate(string? json, int maxBytes = DefaultMaxBytes)
    {
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "maxBytes must be positive.");
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            return ParseFail("Configuration JSON is empty.");
        }

        var byteCount = Encoding.UTF8.GetByteCount(json);
        if (byteCount > maxBytes)
        {
            return ParseFail($"Configuration JSON exceeds maximum allowed size ({byteCount} > {maxBytes} bytes).");
        }

        // Pre-validate root object, explicit schemaVersion, and required settings object.
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                MaxDepth = 16,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
            });

            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ParseFail("Configuration root must be a JSON object.");
            }

            if (!TryGetPropertyCaseInsensitive(doc.RootElement, "schemaVersion", out var versionProp)
                || versionProp.ValueKind != JsonValueKind.Number
                || !versionProp.TryGetInt32(out var version))
            {
                return ParseFail("Missing or invalid integer 'schemaVersion'.");
            }

            if (version != ConfigBundle.CurrentSchemaVersion)
            {
                return ParseFail($"Unsupported configuration schemaVersion {version}; expected {ConfigBundle.CurrentSchemaVersion}.");
            }

            if (!TryGetPropertyCaseInsensitive(doc.RootElement, "settings", out var settingsProp)
                || settingsProp.ValueKind != JsonValueKind.Object)
            {
                return ParseFail("Missing or invalid 'settings' object.");
            }
        }
        catch (JsonException e)
        {
            return ParseFail($"Invalid configuration JSON: {e.Message}");
        }

        ConfigBundle? raw;
        try
        {
            raw = JsonSerializer.Deserialize<ConfigBundle>(json, ReadJsonOptions);
        }
        catch (JsonException e)
        {
            return ParseFail($"Configuration schema validation failed: {e.Message}");
        }

        if (raw is null)
        {
            return ParseFail("Configuration bundle deserialized to null.");
        }

        if (raw.SchemaVersion != ConfigBundle.CurrentSchemaVersion)
        {
            return ParseFail($"Unsupported configuration schemaVersion {raw.SchemaVersion}; expected {ConfigBundle.CurrentSchemaVersion}.");
        }

        if (raw.ExportedAtUtc == default)
        {
            return ParseFail("Missing or invalid 'exportedAtUtc' timestamp.");
        }

        if (string.IsNullOrWhiteSpace(raw.AppVersion) || raw.AppVersion.Length > MaxAppVersionLength)
        {
            return ParseFail("Missing or invalid 'appVersion'.");
        }

        if (raw.Settings is null)
        {
            return ParseFail("Missing 'settings' payload.");
        }

        if (raw.PopupRules is null)
        {
            return ParseFail("Missing 'popupRules' array.");
        }

        if (raw.CleanupExclusions is null)
        {
            return ParseFail("Missing 'cleanupExclusions' array.");
        }

        if (raw.PopupRules.Count > MaxPopupRules)
        {
            return ParseFail($"Too many popupRules entries ({raw.PopupRules.Count} > {MaxPopupRules}).");
        }

        if (raw.CleanupExclusions.Count > MaxCleanupExclusions)
        {
            return ParseFail($"Too many cleanupExclusions entries ({raw.CleanupExclusions.Count} > {MaxCleanupExclusions}).");
        }

        if (raw.HardwareHistory is { Count: > MaxHistorySamples })
        {
            return ParseFail($"Too many hardwareHistory entries ({raw.HardwareHistory.Count} > {MaxHistorySamples}).");
        }

        if (raw.Settings.Shell is { } shell && !Enum.IsDefined(shell))
        {
            return ParseFail($"Invalid settings.shell value '{shell}'.");
        }

        if (!Enum.IsDefined(raw.Settings.Theme))
        {
            return ParseFail($"Invalid settings.theme value '{raw.Settings.Theme}'.");
        }

        var rawMonitor = raw.Settings.DesktopMonitor ?? new ExportedDesktopMonitorSettings();
        if (!Enum.IsDefined(rawMonitor.AutoHideEdge))
        {
            return ParseFail($"Invalid settings.desktopMonitor.autoHideEdge value '{rawMonitor.AutoHideEdge}'.");
        }

        var warnings = new List<string>();
        var sanitizedSettings = SanitizeImportedSettings(raw.Settings, rawMonitor, warnings);

        var validRules = new List<PopupRuleExportEntry>();
        var seenRuleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < raw.PopupRules.Count; i++)
        {
            var rule = raw.PopupRules[i];
            if (rule is null)
            {
                warnings.Add($"Skipped null popup rule at index {i}.");
                continue;
            }

            if (!IsSafePopupRuleForTransfer(rule.Id, rule.ImageName, rule.ExecutablePath, rule.WindowClass, out var reason))
            {
                warnings.Add($"Skipped popup rule '{rule.Id}': {reason}");
                continue;
            }

            if (!seenRuleIds.Add(rule.Id))
            {
                warnings.Add($"Skipped duplicate popup rule '{rule.Id}'.");
                continue;
            }

            validRules.Add(rule with
            {
                ImageName = rule.ImageName.Trim(),
                ExecutablePath = rule.ExecutablePath.Trim(),
                WindowClass = rule.WindowClass?.Trim(),
                CreatedAt = rule.CreatedAt?.ToUniversalTime(),
            });
        }

        var validExclusions = new List<CleanupExclusionEntry>();
        var seenExclusionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < raw.CleanupExclusions.Count; i++)
        {
            var entry = raw.CleanupExclusions[i];
            if (entry is null)
            {
                warnings.Add($"Skipped null cleanup exclusion at index {i}.");
                continue;
            }

            if (!IsSafeExclusionForTransfer(entry, out var reason))
            {
                warnings.Add($"Skipped cleanup exclusion '{entry.Id}': {reason}");
                continue;
            }

            if (!seenExclusionIds.Add(entry.Id.Trim()))
            {
                warnings.Add($"Skipped duplicate cleanup exclusion '{entry.Id}'.");
                continue;
            }

            validExclusions.Add(entry with
            {
                Id = entry.Id.Trim(),
                Pattern = entry.Pattern.Trim(),
                CreatedAt = entry.CreatedAt?.ToUniversalTime(),
            });
        }

        IReadOnlyList<HardwareHistorySample>? validHistory = null;
        if (raw.HardwareHistory is not null)
        {
            var nonEmpty = new List<HardwareHistorySample>(raw.HardwareHistory.Count);
            for (var i = 0; i < raw.HardwareHistory.Count; i++)
            {
                var sample = raw.HardwareHistory[i];
                if (sample is null || sample.TimestampUtc == default)
                {
                    warnings.Add($"Skipped invalid hardware history sample at index {i}.");
                    continue;
                }

                nonEmpty.Add(sample);
            }

            validHistory = HardwareHistoryStore.NormalizeAndCap(nonEmpty, MaxHistorySamples);
        }

        var validated = new ConfigBundle(
            SchemaVersion: ConfigBundle.CurrentSchemaVersion,
            ExportedAtUtc: raw.ExportedAtUtc.ToUniversalTime(),
            AppVersion: raw.AppVersion.Trim(),
            Settings: sanitizedSettings,
            PopupRules: validRules,
            CleanupExclusions: validExclusions,
            HardwareHistory: validHistory);

        return new ConfigParseResult(true, validated, warnings);
    }

    /// <summary>
    /// Applies a validated <see cref="ConfigBundle"/> to in-memory target objects without touching
    /// the host filesystem, registry, or unapproved paths.
    /// </summary>
    public static ConfigImportResult ApplyImport(
        ConfigBundle bundle,
        AppSettings targetSettings,
        List<PopupBlockRule>? targetPopupRules = null,
        List<CleanupExclusionEntry>? targetExclusions = null,
        List<HardwareHistorySample>? targetHistory = null,
        string? targetUserProfilePath = null,
        DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(targetSettings);

        if (bundle.SchemaVersion != ConfigBundle.CurrentSchemaVersion)
        {
            return new ConfigImportResult(
                false, 0, 0, 0, 0, [],
                $"Unsupported configuration schemaVersion {bundle.SchemaVersion}; expected {ConfigBundle.CurrentSchemaVersion}.");
        }

        if (bundle.Settings is null)
        {
            return new ConfigImportResult(false, 0, 0, 0, 0, [], "Configuration bundle is missing settings.");
        }

        var warnings = new List<string>();
        var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();

        string? validUserProfile = null;
        if (!string.IsNullOrWhiteSpace(targetUserProfilePath))
        {
            var trimmed = targetUserProfilePath.Trim().TrimEnd('\\', '/');
            if (!IsUncOrDevicePath(trimmed) && IsDriveQualifiedLocalPath(trimmed) && !HasReservedDosDeviceSegment(trimmed))
            {
                validUserProfile = trimmed.Replace('/', '\\');
            }
            else
            {
                warnings.Add("Ignored invalid targetUserProfilePath; redacted <user> path entries cannot be expanded.");
            }
        }

        // Stage all imports before mutating caller-owned targets so failures never leave partial state.
        var stagedRules = new List<PopupBlockRule>();
        if (targetPopupRules is not null && bundle.PopupRules is not null)
        {
            var existingRuleIds = new HashSet<string>(
                targetPopupRules.Where(static r => r is not null).Select(static r => r.Id),
                StringComparer.OrdinalIgnoreCase);

            foreach (var entry in bundle.PopupRules)
            {
                string? reason = "Null entry.";
                if (entry is null || !IsSafePopupRuleForTransfer(entry.Id, entry.ImageName, entry.ExecutablePath, entry.WindowClass, out reason))
                {
                    warnings.Add($"Skipped popup rule '{entry?.Id ?? "(null)"}': {reason}");
                    continue;
                }

                if (existingRuleIds.Contains(entry.Id))
                {
                    continue;
                }

                var resolvedPath = entry.ExecutablePath.Trim();
                if (ContainsUserToken(resolvedPath))
                {
                    if (validUserProfile is null)
                    {
                        warnings.Add($"Skipped popup rule '{entry.Id}': contains redacted <user> path token without targetUserProfilePath.");
                        continue;
                    }

                    resolvedPath = ExpandUserToken(resolvedPath, validUserProfile);
                }

                if (PopupPolicy.IsProtectedRuleTarget(entry.ImageName, resolvedPath, entry.WindowClass))
                {
                    warnings.Add($"Skipped protected popup rule '{entry.Id}'.");
                    continue;
                }

                existingRuleIds.Add(entry.Id);
                stagedRules.Add(new PopupBlockRule(
                    Id: entry.Id,
                    ImageName: entry.ImageName.Trim(),
                    ExecutablePath: resolvedPath,
                    WindowClass: entry.WindowClass?.Trim(),
                    Enabled: entry.Enabled,
                    CreatedAt: entry.CreatedAt?.ToUniversalTime() ?? now,
                    BlockedCount: 0,
                    LastBlockedAt: null));
            }
        }

        var stagedExclusions = new List<CleanupExclusionEntry>();
        if (targetExclusions is not null && bundle.CleanupExclusions is not null)
        {
            var existingExclusionIds = new HashSet<string>(
                targetExclusions.Where(static e => e is not null).Select(static e => e.Id),
                StringComparer.OrdinalIgnoreCase);

            foreach (var entry in bundle.CleanupExclusions)
            {
                string? reason = "Null entry.";
                if (entry is null || !IsSafeExclusionForTransfer(entry, out reason))
                {
                    warnings.Add($"Skipped cleanup exclusion '{entry?.Id ?? "(null)"}': {reason}");
                    continue;
                }

                var id = entry.Id.Trim();
                if (existingExclusionIds.Contains(id))
                {
                    continue;
                }

                var resolvedPattern = entry.Pattern.Trim();
                if (IsPathExclusionKind(entry.Kind) && ContainsUserToken(resolvedPattern))
                {
                    if (validUserProfile is null)
                    {
                        warnings.Add($"Skipped cleanup exclusion '{id}': contains redacted <user> path token without targetUserProfilePath.");
                        continue;
                    }

                    resolvedPattern = ExpandUserToken(resolvedPattern, validUserProfile);
                }

                existingExclusionIds.Add(id);
                stagedExclusions.Add(new CleanupExclusionEntry(
                    Id: id,
                    Kind: entry.Kind,
                    Pattern: resolvedPattern,
                    Enabled: entry.Enabled,
                    Note: entry.Note,
                    CreatedAt: entry.CreatedAt?.ToUniversalTime() ?? now));
            }
        }

        List<HardwareHistorySample>? mergedHistory = null;
        var importedHistoryCount = 0;
        if (targetHistory is not null && bundle.HardwareHistory is { Count: > 0 })
        {
            var existingTimestamps = new HashSet<DateTimeOffset>(
                targetHistory.Where(static s => s is not null).Select(static s => s.TimestampUtc.ToUniversalTime()));

            var combined = new List<HardwareHistorySample>(targetHistory.Count + bundle.HardwareHistory.Count);
            combined.AddRange(targetHistory.Where(static s => s is not null));

            foreach (var sample in bundle.HardwareHistory)
            {
                if (sample is null || sample.TimestampUtc == default)
                {
                    warnings.Add("Skipped invalid hardware history sample.");
                    continue;
                }

                var utc = sample.TimestampUtc.ToUniversalTime();
                if (existingTimestamps.Add(utc))
                {
                    combined.Add(sample);
                    importedHistoryCount++;
                }
            }

            mergedHistory = HardwareHistoryStore.NormalizeAndCap(combined, MaxHistorySamples).ToList();
        }

        var settingsToApply = SanitizeImportedSettings(
            bundle.Settings,
            bundle.Settings.DesktopMonitor ?? new ExportedDesktopMonitorSettings(),
            warnings);
        var appliedSettingsCount = settingsToApply.ApplyTo(targetSettings);

        if (targetPopupRules is not null && stagedRules.Count > 0)
        {
            targetPopupRules.AddRange(stagedRules);
        }

        if (targetExclusions is not null && stagedExclusions.Count > 0)
        {
            targetExclusions.AddRange(stagedExclusions);
        }

        if (targetHistory is not null && mergedHistory is not null)
        {
            targetHistory.Clear();
            targetHistory.AddRange(mergedHistory);
        }

        return new ConfigImportResult(
            Succeeded: true,
            AppliedSettingsCount: appliedSettingsCount,
            ImportedRulesCount: stagedRules.Count,
            ImportedExclusionsCount: stagedExclusions.Count,
            ImportedHistoryCount: importedHistoryCount,
            Warnings: warnings);
    }

    /// <summary>Redacts Windows user profile segments (<c>[A-Z]:\Users\&lt;segment&gt;</c>) into portable <c>C:\Users\&lt;user&gt;</c> tokens.</summary>
    public static string RedactPath(string? rawPath, string? userProfilePath = null, string? userName = null)
    {
        if (string.IsNullOrEmpty(rawPath))
        {
            return string.Empty;
        }

        var result = rawPath.Trim();
        if (!string.IsNullOrWhiteSpace(userProfilePath))
        {
            var trimmedProfile = userProfilePath.Trim().TrimEnd('\\', '/');
            if (trimmedProfile.Length >= 3)
            {
                var replacement = trimmedProfile.Contains('/') && !trimmedProfile.Contains('\\')
                    ? RedactedUserProfileSlash
                    : RedactedUserProfileBackslash;
                result = result.Replace(trimmedProfile, replacement, StringComparison.OrdinalIgnoreCase);
            }
        }

        result = WindowsUsersBackslashRegex().Replace(result, RedactedUserProfileBackslash);
        result = WindowsUsersSlashRegex().Replace(result, RedactedUserProfileSlash);

        if (!string.IsNullOrWhiteSpace(userName) && userName.Trim().Length >= 3)
        {
            var escaped = Regex.Escape(userName.Trim());
            result = Regex.Replace(result, $@"(?<=[\\/:]){escaped}(?=[\\/]|$)", RedactedUserNameToken, RegexOptions.IgnoreCase);
        }

        return result;
    }

    /// <summary>Redacts embedded user profile paths and optional usernames in free-form text.</summary>
    public static string RedactText(string? input, string? userProfilePath = null, string? userName = null)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var result = input;
        if (!string.IsNullOrWhiteSpace(userProfilePath))
        {
            var trimmedProfile = userProfilePath.Trim().TrimEnd('\\', '/');
            if (trimmedProfile.Length >= 3)
            {
                result = result.Replace(trimmedProfile, RedactedUserProfileBackslash, StringComparison.OrdinalIgnoreCase);
            }
        }

        result = WindowsUsersBackslashTextRegex().Replace(result, RedactedUserProfileBackslash);
        result = WindowsUsersSlashTextRegex().Replace(result, RedactedUserProfileSlash);

        if (!string.IsNullOrWhiteSpace(userName) && userName.Trim().Length >= 3)
        {
            var trimmedUser = userName.Trim();
            if (trimmedUser.All(static c => char.IsLetterOrDigit(c) || c == '_'))
            {
                result = Regex.Replace(result, $@"\b{Regex.Escape(trimmedUser)}\b", RedactedUserNameToken, RegexOptions.IgnoreCase);
            }
            else
            {
                result = result.Replace(trimmedUser, RedactedUserNameToken, StringComparison.OrdinalIgnoreCase);
            }
        }

        return result;
    }

    private static ExportedSettings SanitizeImportedSettings(
        ExportedSettings settings,
        ExportedDesktopMonitorSettings monitor,
        List<string> warnings)
    {
        var language = settings.Language;
        if (language is not null && !AppSettings.Languages.Contains(language))
        {
            warnings.Add($"Ignored unsupported language '{language}'.");
            language = null;
        }

        var lowDisk = Math.Clamp(settings.LowDiskReminderThresholdGb, 5, 200);
        if (lowDisk != settings.LowDiskReminderThresholdGb)
        {
            warnings.Add($"Clamped lowDiskReminderThresholdGb from {settings.LowDiskReminderThresholdGb} to {lowDisk}.");
        }

        var periodic = Math.Clamp(settings.PeriodicReminderDays, 0, 90);
        if (periodic != settings.PeriodicReminderDays)
        {
            warnings.Add($"Clamped periodicReminderDays from {settings.PeriodicReminderDays} to {periodic}.");
        }

        var opacity = double.IsFinite(monitor.Opacity)
            ? Math.Clamp(monitor.Opacity, DesktopMonitorSettings.MinOpacity, DesktopMonitorSettings.MaxOpacity)
            : DesktopMonitorSettings.DefaultOpacity;
        if (!double.IsFinite(monitor.Opacity) || Math.Abs(opacity - monitor.Opacity) > 0.0001)
        {
            warnings.Add($"Clamped desktopMonitor.opacity to {opacity:0.##}.");
        }

        var themeStyle = settings.ThemeStyle;
        if (themeStyle is not null && !ThemeStyleRegistry.IsValidId(themeStyle))
        {
            warnings.Add($"Ignored invalid themeStyle '{themeStyle}'.");
            themeStyle = ThemeStyleRegistry.DefaultId;
        }

        return settings with
        {
            Language = language,
            LowDiskReminderThresholdGb = lowDisk,
            PeriodicReminderDays = periodic,
            DesktopMonitor = monitor with { Opacity = opacity },
            ThemeStyle = themeStyle ?? ThemeStyleRegistry.DefaultId,
        };
    }

    private static bool IsSafePopupRuleForTransfer(
        string? id,
        string? imageName,
        string? executablePath,
        string? windowClass,
        out string? reason)
    {
        reason = null;
        if (!PopupPolicy.IsValidRuleId(id))
        {
            reason = "Invalid popup rule ID.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(imageName) || imageName.Contains('\0') || imageName.Any(static c => c < ' '))
        {
            reason = "Invalid image name.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(executablePath) || executablePath.Contains('\0') || executablePath.Any(static c => c < ' '))
        {
            reason = "Invalid executable path.";
            return false;
        }

        var trimmedPath = executablePath.Trim();
        if (IsUncOrDevicePath(trimmedPath) || !IsDriveQualifiedLocalPath(trimmedPath) || HasReservedDosDeviceSegment(trimmedPath))
        {
            reason = "Executable path must be a local drive-qualified path.";
            return false;
        }

        if (PopupPolicy.IsProtectedRuleTarget(imageName, trimmedPath, windowClass))
        {
            reason = "Protected OS, shell, security, or self target is not allowed.";
            return false;
        }

        return true;
    }

    private static bool IsSafeExclusionForTransfer(CleanupExclusionEntry? entry, out string? reason)
    {
        reason = null;
        if (!CleanupExclusionStore.IsValidEntry(entry))
        {
            reason = "Invalid cleanup exclusion entry.";
            return false;
        }

        var e = entry!;
        if (e.Pattern.Any(static c => c < ' '))
        {
            reason = "Exclusion pattern contains control characters.";
            return false;
        }

        if (e.Kind == CleanupExclusionKind.Extension)
        {
            if (CleanupExclusionMatcher.NormalizeExtension(e.Pattern).Length == 0)
            {
                reason = "Invalid file extension exclusion pattern.";
                return false;
            }
        }
        else if (IsPathExclusionKind(e.Kind))
        {
            var trimmed = e.Pattern.Trim();
            if (IsUncOrDevicePath(trimmed))
            {
                reason = "UNC and device paths are not allowed in portable exclusions.";
                return false;
            }
        }

        return true;
    }

    private static bool IsPathExclusionKind(CleanupExclusionKind kind) =>
        kind is CleanupExclusionKind.ExactPath or CleanupExclusionKind.PrefixPath or CleanupExclusionKind.GlobPattern;

    private static bool ContainsUserToken(string path) =>
        UserTokenPrefixRegex().IsMatch(path);

    private static string ExpandUserToken(string path, string userProfilePath) =>
        UserTokenPrefixRegex().Replace(path, userProfilePath);

    private static bool IsUncOrDevicePath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal)
        || path.StartsWith("//", StringComparison.Ordinal)
        || path.StartsWith(@"\??\", StringComparison.Ordinal)
        || path.StartsWith("/??/", StringComparison.Ordinal);

    private static bool IsDriveQualifiedLocalPath(string path) =>
        path.Length >= 3
        && char.IsAsciiLetter(path[0])
        && path[1] == ':'
        && (path[2] == '\\' || path[2] == '/');

    private static bool HasReservedDosDeviceSegment(string path)
    {
        var parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.Length == 2 && char.IsAsciiLetter(part[0]) && part[1] == ':')
            {
                continue;
            }

            var dot = part.IndexOf('.');
            var stem = dot >= 0 ? part[..dot] : part;
            if (ReservedDosNames.Contains(stem.TrimEnd(' ')))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static ConfigParseResult ParseFail(string error) =>
        new(false, null, [], error);

    private static string GetDefaultAppVersion() =>
        typeof(ConfigTransferService).Assembly.GetName().Version?.ToString(3) ?? DefaultAppVersion;

    private static void TryDeleteQuietly(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"(?i)(?<![A-Za-z0-9])[A-Z]:\\Users\\[^\\/\r\n""']+")]
    private static partial Regex WindowsUsersBackslashRegex();

    [GeneratedRegex(@"(?i)(?<![A-Za-z0-9])[A-Z]:/Users/[^/\r\n""']+")]
    private static partial Regex WindowsUsersSlashRegex();

    [GeneratedRegex(@"(?i)(?<![A-Za-z0-9])[A-Z]:\\Users\\[^\s\\/\r\n""']+")]
    private static partial Regex WindowsUsersBackslashTextRegex();

    [GeneratedRegex(@"(?i)(?<![A-Za-z0-9])[A-Z]:/Users/[^\s/\r\n""']+")]
    private static partial Regex WindowsUsersSlashTextRegex();

    [GeneratedRegex(@"(?i)(?<![A-Za-z0-9])C:[\\/]Users[\\/]<user>(?=[\\/]|$)")]
    private static partial Regex UserTokenPrefixRegex();
}
