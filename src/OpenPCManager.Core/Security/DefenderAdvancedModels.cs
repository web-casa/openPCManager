using OpenPCManager.Core.Hardening;

namespace OpenPCManager.Core.Security;

public enum DefenderExclusionKind { Path, Extension, Process, IpAddress }

public enum DefenderExclusionRisk { Low, Medium, High, Critical }

/// <summary>One audited Microsoft Defender exclusion entry with risk level and machine-readable reason keys.</summary>
public sealed record DefenderExclusionEntry(
    DefenderExclusionKind Kind,
    string Value,
    DefenderExclusionRisk Risk,
    IReadOnlyList<string> ReasonKeys);

/// <summary>Result of auditing all Microsoft Defender exclusion lists.</summary>
public sealed record DefenderExclusionAudit(
    bool IsAvailable,
    bool AccessDenied,
    IReadOnlyList<DefenderExclusionEntry> Entries,
    DateTimeOffset ReadAtUtc,
    string? UnavailableReason = null)
{
    public int TotalCount => Entries.Count;
    public int CriticalCount => Entries.Count(e => e.Risk == DefenderExclusionRisk.Critical);
    public int HighCount => Entries.Count(e => e.Risk == DefenderExclusionRisk.High);
    public int MediumCount => Entries.Count(e => e.Risk == DefenderExclusionRisk.Medium);
    public int LowCount => Entries.Count(e => e.Risk == DefenderExclusionRisk.Low);
}

/// <summary>Pure, deterministic classifier for Microsoft Defender exclusion risk assessment.</summary>
public static class DefenderExclusionPolicy
{
    public const string ReasonWildcardAll = "exclusion.wildcard_all";
    public const string ReasonWholeDrive = "exclusion.whole_drive";
    public const string ReasonSystemRoot = "exclusion.system_root";
    public const string ReasonUserProfileRoot = "exclusion.user_profile_root";
    public const string ReasonDownloadsFolder = "exclusion.downloads_folder";
    public const string ReasonDesktopFolder = "exclusion.desktop_folder";
    public const string ReasonTempFolder = "exclusion.temp_folder";
    public const string ReasonAppDataFolder = "exclusion.appdata_folder";
    public const string ReasonProgramFilesRoot = "exclusion.program_files_root";
    public const string ReasonBroadWildcardPath = "exclusion.broad_wildcard_path";
    public const string ReasonAmbiguousPath = "exclusion.relative_or_ambiguous_path";
    public const string ReasonBroadExecutableExtension = "exclusion.broad_executable_extension";
    public const string ReasonBroadScriptExtension = "exclusion.broad_script_extension";
    public const string ReasonBroadMacroOrArchiveExtension = "exclusion.broad_document_macro_extension";
    public const string ReasonSystemProcess = "exclusion.system_process";
    public const string ReasonBareProcessName = "exclusion.bare_process_name";
    public const string ReasonWildcardIp = "exclusion.wildcard_ip";
    public const string ReasonSpecific = "exclusion.specific";

    private static readonly HashSet<string> ExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".scr", ".com", ".msi", ".ocx", ".cpl",
    };

    private static readonly HashSet<string> ScriptExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ps1", ".psm1", ".bat", ".cmd", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".jar", ".py",
    };

    private static readonly HashSet<string> MacroOrArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docm", ".xlsm", ".pptm", ".dotm", ".xltm", ".lnk", ".iso", ".vhd", ".vhdx", ".zip", ".rar", ".7z",
    };

    private static readonly HashSet<string> HighRiskProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell.exe", "pwsh.exe", "cmd.exe", "wscript.exe", "cscript.exe",
        "mshta.exe", "rundll32.exe", "regsvr32.exe", "explorer.exe", "svchost.exe",
        "lsass.exe", "msiexec.exe", "certutil.exe", "bitsadmin.exe",
    };

    public static DefenderExclusionAudit Audit(
        IReadOnlyList<string>? paths,
        IReadOnlyList<string>? extensions,
        IReadOnlyList<string>? processes,
        IReadOnlyList<string>? ipAddresses = null,
        bool isAvailable = true,
        bool accessDenied = false,
        string? unavailableReason = null,
        DateTimeOffset? readAtUtc = null,
        string? userProfile = null)
    {
        var entries = new List<DefenderExclusionEntry>();
        AddAll(entries, DefenderExclusionKind.Path, paths, userProfile);
        AddAll(entries, DefenderExclusionKind.Extension, extensions, userProfile);
        AddAll(entries, DefenderExclusionKind.Process, processes, userProfile);
        AddAll(entries, DefenderExclusionKind.IpAddress, ipAddresses, userProfile);

        var sorted = entries
            .OrderByDescending(e => e.Risk)
            .ThenBy(e => e.Kind)
            .ThenBy(e => e.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new DefenderExclusionAudit(
            isAvailable,
            accessDenied,
            sorted,
            readAtUtc ?? DateTimeOffset.UtcNow,
            unavailableReason);
    }

    public static DefenderExclusionEntry Classify(DefenderExclusionKind kind, string rawValue, string? userProfile = null)
    {
        var value = (rawValue ?? string.Empty).Trim();
        return kind switch
        {
            DefenderExclusionKind.Path => ClassifyPath(value, userProfile),
            DefenderExclusionKind.Extension => ClassifyExtension(value),
            DefenderExclusionKind.Process => ClassifyProcess(value),
            DefenderExclusionKind.IpAddress => ClassifyIpAddress(value),
            _ => new DefenderExclusionEntry(kind, value, DefenderExclusionRisk.Medium, [ReasonAmbiguousPath]),
        };
    }

    private static void AddAll(
        List<DefenderExclusionEntry> target,
        DefenderExclusionKind kind,
        IReadOnlyList<string>? values,
        string? userProfile)
    {
        if (values is null)
        {
            return;
        }

        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            target.Add(Classify(kind, value, userProfile));
        }
    }

    private static DefenderExclusionEntry ClassifyPath(string raw, string? userProfile)
    {
        var reasons = new List<string>();
        var risk = DefenderExclusionRisk.Low;

        var normalized = NormalizePath(raw);
        if (normalized.Length == 0)
        {
            return new(DefenderExclusionKind.Path, raw, DefenderExclusionRisk.Medium, [ReasonAmbiguousPath]);
        }

        if (IsGlobalWildcard(normalized))
        {
            AddReason(reasons, ref risk, ReasonWildcardAll, DefenderExclusionRisk.Critical);
        }

        if (IsWholeDrive(normalized))
        {
            AddReason(reasons, ref risk, ReasonWholeDrive, DefenderExclusionRisk.Critical);
        }

        if (IsSystemRoot(normalized))
        {
            AddReason(reasons, ref risk, ReasonSystemRoot, DefenderExclusionRisk.Critical);
        }

        if (IsUserProfileRoot(normalized, userProfile))
        {
            AddReason(reasons, ref risk, ReasonUserProfileRoot, DefenderExclusionRisk.Critical);
        }

        if (IsDownloadsPath(normalized))
        {
            AddReason(reasons, ref risk, ReasonDownloadsFolder, DefenderExclusionRisk.High);
        }

        if (IsDesktopPath(normalized))
        {
            AddReason(reasons, ref risk, ReasonDesktopFolder, DefenderExclusionRisk.High);
        }

        if (IsTempPath(normalized))
        {
            AddReason(reasons, ref risk, ReasonTempFolder, DefenderExclusionRisk.High);
        }

        if (IsAppDataPath(normalized))
        {
            AddReason(reasons, ref risk, ReasonAppDataFolder, DefenderExclusionRisk.High);
        }

        if (IsProgramFilesRoot(normalized))
        {
            AddReason(reasons, ref risk, ReasonProgramFilesRoot, DefenderExclusionRisk.High);
        }

        if (normalized.Contains('*') || normalized.Contains('?'))
        {
            AddReason(reasons, ref risk, ReasonBroadWildcardPath, DefenderExclusionRisk.Medium);
        }

        if (!IsDriveQualifiedOrEnvRooted(normalized) && !IsGlobalWildcard(normalized))
        {
            AddReason(reasons, ref risk, ReasonAmbiguousPath, DefenderExclusionRisk.Medium);
        }

        if (reasons.Count == 0)
        {
            reasons.Add(ReasonSpecific);
        }

        return new(DefenderExclusionKind.Path, raw, risk, reasons);
    }

    private static DefenderExclusionEntry ClassifyExtension(string raw)
    {
        var trimmed = raw.Trim();
        if (IsGlobalWildcard(trimmed) || trimmed.Equals(".", StringComparison.Ordinal))
        {
            return new(DefenderExclusionKind.Extension, raw, DefenderExclusionRisk.Critical, [ReasonWildcardAll]);
        }

        var normalized = trimmed.StartsWith("*.", StringComparison.Ordinal)
            ? trimmed[1..]
            : trimmed.StartsWith('.') ? trimmed : "." + trimmed;

        if (normalized.Contains('*') || normalized.Contains('?'))
        {
            return new(DefenderExclusionKind.Extension, raw, DefenderExclusionRisk.High, [ReasonBroadWildcardPath]);
        }

        if (ExecutableExtensions.Contains(normalized))
        {
            return new(DefenderExclusionKind.Extension, raw, DefenderExclusionRisk.Critical, [ReasonBroadExecutableExtension]);
        }

        if (ScriptExtensions.Contains(normalized))
        {
            return new(DefenderExclusionKind.Extension, raw, DefenderExclusionRisk.High, [ReasonBroadScriptExtension]);
        }

        if (MacroOrArchiveExtensions.Contains(normalized))
        {
            return new(DefenderExclusionKind.Extension, raw, DefenderExclusionRisk.Medium, [ReasonBroadMacroOrArchiveExtension]);
        }

        return new(DefenderExclusionKind.Extension, raw, DefenderExclusionRisk.Low, [ReasonSpecific]);
    }

    private static DefenderExclusionEntry ClassifyProcess(string raw)
    {
        var normalized = raw.Trim().Replace('/', '\\');
        if (IsGlobalWildcard(normalized))
        {
            return new(DefenderExclusionKind.Process, raw, DefenderExclusionRisk.Critical, [ReasonWildcardAll]);
        }

        var reasons = new List<string>();
        var risk = DefenderExclusionRisk.Low;

        var lastSlash = normalized.LastIndexOf('\\');
        var fileName = lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;

        if (HighRiskProcesses.Contains(fileName))
        {
            AddReason(reasons, ref risk, ReasonSystemProcess, DefenderExclusionRisk.Critical);
        }

        if (normalized.Contains('*') || normalized.Contains('?'))
        {
            AddReason(reasons, ref risk, ReasonBroadWildcardPath, DefenderExclusionRisk.High);
        }

        if (lastSlash < 0)
        {
            AddReason(reasons, ref risk, ReasonBareProcessName, DefenderExclusionRisk.Medium);
        }

        if (reasons.Count == 0)
        {
            reasons.Add(ReasonSpecific);
        }

        return new(DefenderExclusionKind.Process, raw, risk, reasons);
    }

    private static DefenderExclusionEntry ClassifyIpAddress(string raw)
    {
        var trimmed = raw.Trim();
        if (IsGlobalWildcard(trimmed)
            || trimmed.Equals("0.0.0.0/0", StringComparison.Ordinal)
            || trimmed.Equals("::/0", StringComparison.Ordinal)
            || trimmed.Equals("0.0.0.0", StringComparison.Ordinal))
        {
            return new(DefenderExclusionKind.IpAddress, raw, DefenderExclusionRisk.Critical, [ReasonWildcardIp]);
        }

        if (trimmed.Contains('*'))
        {
            return new(DefenderExclusionKind.IpAddress, raw, DefenderExclusionRisk.High, [ReasonBroadWildcardPath]);
        }

        return new(DefenderExclusionKind.IpAddress, raw, DefenderExclusionRisk.Low, [ReasonSpecific]);
    }

    private static void AddReason(
        List<string> reasons,
        ref DefenderExclusionRisk currentRisk,
        string key,
        DefenderExclusionRisk addedRisk)
    {
        if (!reasons.Contains(key, StringComparer.Ordinal))
        {
            reasons.Add(key);
        }

        if (addedRisk > currentRisk)
        {
            currentRisk = addedRisk;
        }
    }

    private static string NormalizePath(string raw)
    {
        var s = raw.Trim().Replace('/', '\\');
        while (s.Contains(@"\\", StringComparison.Ordinal) && !s.StartsWith(@"\\", StringComparison.Ordinal))
        {
            s = s.Replace(@"\\", @"\", StringComparison.Ordinal);
        }

        return s.TrimEnd('\\');
    }

    private static bool IsGlobalWildcard(string s) =>
        s is "*" or "*.*" or "**" or @"*\*" or @"*\*.*";

    private static bool IsWholeDrive(string normalized)
    {
        // Matches "C:", "C:\*", "C:\*.*", or bare drive letter pattern.
        if (normalized.Length == 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':')
        {
            return true;
        }

        if (normalized.Length >= 4
            && char.IsAsciiLetter(normalized[0])
            && normalized[1] == ':'
            && normalized[2] == '\\')
        {
            var rest = normalized[3..];
            return IsGlobalWildcard(rest);
        }

        return false;
    }

    private static bool IsSystemRoot(string normalized)
    {
        if (normalized.Equals("%SystemRoot%", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("%WinDir%", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals(@"%SystemRoot%\System32", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals(@"%WinDir%\System32", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (StripDrivePrefix(normalized) is { } rel)
        {
            return rel.Equals("Windows", StringComparison.OrdinalIgnoreCase)
                || rel.Equals(@"Windows\*", StringComparison.OrdinalIgnoreCase)
                || rel.Equals(@"Windows\System32", StringComparison.OrdinalIgnoreCase)
                || rel.Equals(@"Windows\SysWOW64", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool IsUserProfileRoot(string normalized, string? userProfile)
    {
        if (normalized.Equals("%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals(@"%USERPROFILE%\*", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("%HOMEDRIVE%%HOMEPATH%", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            var normProfile = NormalizePath(userProfile);
            if (normalized.Equals(normProfile, StringComparison.OrdinalIgnoreCase)
                || normalized.Equals(normProfile + @"\*", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (StripDrivePrefix(normalized) is { } rel)
        {
            if (rel.Equals("Users", StringComparison.OrdinalIgnoreCase)
                || rel.Equals(@"Users\*", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (rel.StartsWith(@"Users\", StringComparison.OrdinalIgnoreCase))
            {
                var afterUsers = rel[@"Users\".Length..];
                var parts = afterUsers.Split('\\', StringSplitOptions.RemoveEmptyEntries);
                return parts.Length == 1 || (parts.Length == 2 && IsGlobalWildcard(parts[1]));
            }
        }

        return false;
    }

    private static bool IsDownloadsPath(string normalized) =>
        EndsWithSegmentOrWildcard(normalized, "Downloads")
        || normalized.Equals(@"%USERPROFILE%\Downloads", StringComparison.OrdinalIgnoreCase);

    private static bool IsDesktopPath(string normalized) =>
        EndsWithSegmentOrWildcard(normalized, "Desktop")
        || normalized.Equals(@"%USERPROFILE%\Desktop", StringComparison.OrdinalIgnoreCase);

    private static bool IsTempPath(string normalized)
    {
        if (normalized.Equals("%TEMP%", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("%TMP%", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith(@"%TEMP%\", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith(@"%TMP%\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (StripDrivePrefix(normalized) is { } rel)
        {
            if (rel.Equals(@"Windows\Temp", StringComparison.OrdinalIgnoreCase)
                || rel.StartsWith(@"Windows\Temp\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return ContainsSegment(normalized, "Temp") && ContainsSegment(normalized, "Local")
            || EndsWithSegmentOrWildcard(normalized, "Temp");
    }

    private static bool IsAppDataPath(string normalized)
    {
        if (normalized.Equals("%APPDATA%", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("%LOCALAPPDATA%", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals(@"%APPDATA%\*", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals(@"%LOCALAPPDATA%\*", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return EndsWithSegmentOrWildcard(normalized, "AppData")
            || normalized.EndsWith(@"\AppData\Local", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(@"\AppData\Roaming", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(@"\AppData\LocalLow", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(@"\AppData\Local\*", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(@"\AppData\Roaming\*", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsProgramFilesRoot(string normalized)
    {
        if (normalized.Equals("%ProgramFiles%", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("%ProgramFiles(x86)%", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("%ProgramData%", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (StripDrivePrefix(normalized) is { } rel)
        {
            return rel.Equals("Program Files", StringComparison.OrdinalIgnoreCase)
                || rel.Equals(@"Program Files\*", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase)
                || rel.Equals(@"Program Files (x86)\*", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("ProgramData", StringComparison.OrdinalIgnoreCase)
                || rel.Equals(@"ProgramData\*", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string? StripDrivePrefix(string normalized)
    {
        if (normalized.Length >= 3
            && char.IsAsciiLetter(normalized[0])
            && normalized[1] == ':'
            && normalized[2] == '\\')
        {
            return normalized[3..];
        }

        return null;
    }

    private static bool IsDriveQualifiedOrEnvRooted(string normalized) =>
        (normalized.Length >= 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':')
        || (normalized.StartsWith('%') && normalized.IndexOf('%', 1) > 1);

    private static bool EndsWithSegmentOrWildcard(string normalized, string segment) =>
        normalized.Equals(segment, StringComparison.OrdinalIgnoreCase)
        || normalized.EndsWith(@"\" + segment, StringComparison.OrdinalIgnoreCase)
        || normalized.EndsWith(@"\" + segment + @"\*", StringComparison.OrdinalIgnoreCase)
        || normalized.EndsWith(@"\" + segment + @"\*.*", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsSegment(string normalized, string segment) =>
        normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries)
            .Any(p => p.Equals(segment, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Action modes for Microsoft Defender Attack Surface Reduction (ASR) rules.</summary>
public enum AsrRuleMode
{
    Unknown = -1,
    Disabled = 0,
    Block = 1,
    Audit = 2,
    Warn = 6,
}

/// <summary>Definition of a curated home-friendly Microsoft Defender ASR rule.</summary>
public sealed record AsrRuleDefinition(
    string Guid,
    string Id,
    string NameKey,
    string DescriptionKey,
    string DocsUrl,
    AsrRuleMode RecommendedConservative,
    AsrRuleMode RecommendedBalanced,
    AsrRuleMode RecommendedStrict);

/// <summary>Observed state for one ASR rule.</summary>
public sealed record AsrRuleStatus(AsrRuleDefinition Rule, AsrRuleMode Mode, bool IsConfigured);

/// <summary>Curated catalog of 7 home-friendly Attack Surface Reduction rules with verified Microsoft GUIDs.</summary>
public static class AsrCatalog
{
    public const string ReferenceDocsUrl =
        "https://learn.microsoft.com/en-us/defender-endpoint/attack-surface-reduction-rules-reference";

    public const string VulnerableSignedDriversGuid = "56a863a9-875e-4185-98a7-b882c64b5ce5";
    public const string LsassCredentialTheftGuid = "9e6c4e1f-7d60-472f-ba1a-a39ef669e4b2";
    public const string EmailExecutableContentGuid = "be9ba2d9-53ea-4cdc-84e5-9b1eeee46550";
    public const string ObfuscatedScriptsGuid = "5beb7efe-fd9a-4556-801d-275e5ffc04cc";
    public const string ScriptDownloadedExeGuid = "d3e037e1-3eb8-44c8-a917-57927947596d";
    public const string UsbUntrustedProcessesGuid = "b2b3f03d-00a1-49fc-bada-678cf7feccf7";
    public const string OfficeMacroWin32ApiGuid = "92e97fa1-2edf-4476-bdd6-9dd0b4dddc7b";

    public static IReadOnlyList<AsrRuleDefinition> All { get; } =
    [
        new(
            VulnerableSignedDriversGuid,
            "asr.vulnerable_signed_drivers",
            "Asr_VulnerableDrivers_Name",
            "Asr_VulnerableDrivers_Desc",
            ReferenceDocsUrl,
            AsrRuleMode.Audit,
            AsrRuleMode.Warn,
            AsrRuleMode.Block),
        new(
            LsassCredentialTheftGuid,
            "asr.lsass_credential_theft",
            "Asr_LsassCredentialTheft_Name",
            "Asr_LsassCredentialTheft_Desc",
            ReferenceDocsUrl,
            AsrRuleMode.Audit,
            AsrRuleMode.Audit,
            AsrRuleMode.Block),
        new(
            EmailExecutableContentGuid,
            "asr.email_executable_content",
            "Asr_EmailExecutable_Name",
            "Asr_EmailExecutable_Desc",
            ReferenceDocsUrl,
            AsrRuleMode.Audit,
            AsrRuleMode.Block,
            AsrRuleMode.Block),
        new(
            ObfuscatedScriptsGuid,
            "asr.obfuscated_scripts",
            "Asr_ObfuscatedScripts_Name",
            "Asr_ObfuscatedScripts_Desc",
            ReferenceDocsUrl,
            AsrRuleMode.Disabled,
            AsrRuleMode.Audit,
            AsrRuleMode.Block),
        new(
            ScriptDownloadedExeGuid,
            "asr.script_downloaded_exe",
            "Asr_ScriptDownloadedExe_Name",
            "Asr_ScriptDownloadedExe_Desc",
            ReferenceDocsUrl,
            AsrRuleMode.Disabled,
            AsrRuleMode.Block,
            AsrRuleMode.Block),
        new(
            UsbUntrustedProcessesGuid,
            "asr.usb_untrusted_processes",
            "Asr_UsbUntrusted_Name",
            "Asr_UsbUntrusted_Desc",
            ReferenceDocsUrl,
            AsrRuleMode.Disabled,
            AsrRuleMode.Warn,
            AsrRuleMode.Block),
        new(
            OfficeMacroWin32ApiGuid,
            "asr.office_macro_win32_api",
            "Asr_OfficeMacroWin32_Name",
            "Asr_OfficeMacroWin32_Desc",
            ReferenceDocsUrl,
            AsrRuleMode.Disabled,
            AsrRuleMode.Audit,
            AsrRuleMode.Block),
    ];

    private static readonly Dictionary<string, AsrRuleDefinition> ByGuid =
        All.ToDictionary(r => r.Guid, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, AsrRuleDefinition> ById =
        All.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);

    public static bool TryNormalizeGuid(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrEmpty(raw) || raw.Length != 36)
        {
            return false;
        }

        if (!Guid.TryParseExact(raw, "D", out var parsed))
        {
            return false;
        }

        normalized = parsed.ToString("D");
        return true;
    }

    public static AsrRuleDefinition? FindByGuid(string? guid) =>
        TryNormalizeGuid(guid, out var normalized) && ByGuid.TryGetValue(normalized, out var def) ? def : null;

    public static AsrRuleDefinition? FindById(string? id) =>
        id is not null && ById.TryGetValue(id, out var def) ? def : null;

    public static bool IsKnownGuid(string? guid) => FindByGuid(guid) is not null;

    public static AsrRuleMode ParseMode(int? rawAction) => rawAction switch
    {
        0 => AsrRuleMode.Disabled,
        1 => AsrRuleMode.Block,
        2 => AsrRuleMode.Audit,
        6 => AsrRuleMode.Warn,
        _ => AsrRuleMode.Unknown,
    };

    public static bool IsValidActionMode(AsrRuleMode mode) =>
        mode is AsrRuleMode.Disabled or AsrRuleMode.Block or AsrRuleMode.Audit or AsrRuleMode.Warn;

    public static int ToRawAction(AsrRuleMode mode) => IsValidActionMode(mode)
        ? (int)mode
        : throw new ArgumentOutOfRangeException(nameof(mode), mode, "ASR mode must be Disabled, Block, Audit, or Warn.");

    public static AsrRuleMode RecommendedModeFor(AsrRuleDefinition rule, SecurityPresetLevel preset)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return preset switch
        {
            SecurityPresetLevel.Conservative => rule.RecommendedConservative,
            SecurityPresetLevel.Balanced => rule.RecommendedBalanced,
            SecurityPresetLevel.Strict => rule.RecommendedStrict,
            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null),
        };
    }
}

/// <summary>Controlled Folder Access (CFA) enforcement modes.</summary>
public enum CfaMode
{
    Unknown = -1,
    Disabled = 0,
    Enabled = 1,
    AuditMode = 2,
}

public sealed record CfaProtectedFolderEntry(string Path, bool IsDefaultFolder, bool IsValid, string? ErrorKey = null);

public sealed record CfaAllowedAppEntry(string Path, bool IsSystemOrBroad, bool IsValid, string? WarningKey = null);

public sealed record CfaStatus(
    bool IsAvailable,
    bool AccessDenied,
    CfaMode Mode,
    IReadOnlyList<CfaProtectedFolderEntry> ProtectedFolders,
    IReadOnlyList<CfaAllowedAppEntry> AllowedApplications,
    DateTimeOffset ReadAtUtc,
    string? UnavailableReason = null);

/// <summary>Pure validation and classification policy for Controlled Folder Access (CFA).</summary>
public static class CfaPolicy
{
    public const string ErrorInvalidPath = "cfa.invalid_path";
    public const string ErrorUncNotAllowed = "cfa.unc_not_allowed";
    public const string ErrorWildcardNotAllowed = "cfa.wildcard_not_allowed";
    public const string ErrorDriveRootNotAllowed = "cfa.drive_root_not_allowed";
    public const string ErrorSystemRootNotAllowed = "cfa.system_root_not_allowed";
    public const string ErrorNotExecutable = "cfa.not_executable";
    public const string WarningBroadLolBin = "cfa.allowed_app_broad_lolbin";

    private static readonly HashSet<string> BroadOrLolBinNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell.exe", "pwsh.exe", "cmd.exe", "wscript.exe", "cscript.exe",
        "mshta.exe", "rundll32.exe", "regsvr32.exe", "certutil.exe", "explorer.exe",
    };

    private static readonly HashSet<string> DefaultFolderLeafNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Documents", "Pictures", "Videos", "Music", "Desktop", "Favorites",
    };

    public static CfaMode ParseMode(int? rawValue) => rawValue switch
    {
        0 => CfaMode.Disabled,
        1 => CfaMode.Enabled,
        2 => CfaMode.AuditMode,
        _ => CfaMode.Unknown,
    };

    public static bool IsValidMode(CfaMode mode) =>
        mode is CfaMode.Disabled or CfaMode.Enabled or CfaMode.AuditMode;

    public static int ToRawMode(CfaMode mode) => IsValidMode(mode)
        ? (int)mode
        : throw new ArgumentOutOfRangeException(nameof(mode), mode, "CFA mode must be Disabled, Enabled, or AuditMode.");

    public static (bool IsValid, string Normalized, string? ErrorKey) ValidateProtectedFolder(string? rawPath)
    {
        if (!TryValidateLocalAbsolutePath(rawPath, out var normalized, out var errorKey))
        {
            return (false, normalized, errorKey);
        }

        if (IsDriveRoot(normalized))
        {
            return (false, normalized, ErrorDriveRootNotAllowed);
        }

        if (IsWindowsSystemPath(normalized))
        {
            return (false, normalized, ErrorSystemRootNotAllowed);
        }

        return (true, normalized, null);
    }

    public static (bool IsValid, string Normalized, bool IsBroadOrLolBin, string? WarningKey) ValidateAllowedApp(string? rawPath)
    {
        if (!TryValidateLocalAbsolutePath(rawPath, out var normalized, out var errorKey))
        {
            return (false, normalized, false, errorKey);
        }

        if (!normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return (false, normalized, false, ErrorNotExecutable);
        }

        var slash = normalized.LastIndexOf('\\');
        var fileName = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        var isBroad = BroadOrLolBinNames.Contains(fileName);
        return (true, normalized, isBroad, isBroad ? WarningBroadLolBin : null);
    }

    public static CfaStatus BuildStatus(
        CfaMode mode,
        IReadOnlyList<string>? protectedFolders,
        IReadOnlyList<string>? allowedApps,
        bool isAvailable = true,
        bool accessDenied = false,
        string? unavailableReason = null,
        DateTimeOffset? readAtUtc = null)
    {
        var folders = (protectedFolders ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p =>
            {
                var (isValid, norm, err) = ValidateProtectedFolder(p);
                var leaf = norm.TrimEnd('\\').Split('\\').LastOrDefault() ?? string.Empty;
                var isDefault = isValid && DefaultFolderLeafNames.Contains(leaf);
                return new CfaProtectedFolderEntry(p.Trim(), isDefault, isValid, err);
            })
            .ToList();

        var apps = (allowedApps ?? [])
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a =>
            {
                var (isValid, _, isBroad, warning) = ValidateAllowedApp(a);
                return new CfaAllowedAppEntry(a.Trim(), isBroad, isValid, warning);
            })
            .ToList();

        return new CfaStatus(
            isAvailable,
            accessDenied,
            mode,
            folders,
            apps,
            readAtUtc ?? DateTimeOffset.UtcNow,
            unavailableReason);
    }

    private static bool TryValidateLocalAbsolutePath(string? rawPath, out string normalized, out string? errorKey)
    {
        normalized = string.Empty;
        errorKey = null;

        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Any(char.IsControl))
        {
            errorKey = ErrorInvalidPath;
            return false;
        }

        var trimmed = rawPath.Trim().Replace('/', '\\');
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            errorKey = ErrorUncNotAllowed;
            return false;
        }

        if (trimmed.Contains('*') || trimmed.Contains('?'))
        {
            errorKey = ErrorWildcardNotAllowed;
            return false;
        }

        if (trimmed.Length < 3
            || !char.IsAsciiLetter(trimmed[0])
            || trimmed[1] != ':'
            || trimmed[2] != '\\')
        {
            errorKey = ErrorInvalidPath;
            return false;
        }

        normalized = trimmed.Length > 3 ? trimmed.TrimEnd('\\') : trimmed;
        return true;
    }

    private static bool IsDriveRoot(string normalized) =>
        normalized.Length == 3
        && char.IsAsciiLetter(normalized[0])
        && normalized[1] == ':'
        && normalized[2] == '\\';

    private static bool IsWindowsSystemPath(string normalized)
    {
        var rest = normalized[3..];
        return rest.Equals("Windows", StringComparison.OrdinalIgnoreCase)
            || rest.StartsWith(@"Windows\", StringComparison.OrdinalIgnoreCase);
    }
}

public enum VbsStatus
{
    Unknown = -1,
    NotEnabled = 0,
    EnabledNotRunning = 1,
    Running = 2,
}

public enum BitLockerProtectionState
{
    Off = 0,
    On = 1,
    Unknown = 2,
}

public enum BitLockerConversionState
{
    Unknown = -1,
    FullyDecrypted = 0,
    FullyEncrypted = 1,
    EncryptionInProgress = 2,
    DecryptionInProgress = 3,
    EncryptionPaused = 4,
    DecryptionPaused = 5,
}

public sealed record DeviceGuardStatus(
    bool IsAvailable,
    bool AccessDenied,
    VbsStatus VbsStatus,
    bool? HvciConfigured,
    bool? HvciRunning,
    bool? CredentialGuardConfigured,
    bool? CredentialGuardRunning,
    IReadOnlyList<int> SecurityServicesConfigured,
    IReadOnlyList<int> SecurityServicesRunning,
    string? UnavailableReason = null);

public sealed record BitLockerVolumeStatus(
    string DriveLetter,
    BitLockerProtectionState ProtectionStatus,
    BitLockerConversionState ConversionStatus,
    int? EncryptionMethod,
    string? PersistentVolumeId = null);

public sealed record BitLockerBaseline(
    bool IsAvailable,
    bool AccessDenied,
    IReadOnlyList<BitLockerVolumeStatus> Volumes,
    string? UnavailableReason = null);

public sealed record SmartScreenBaseline(
    bool IsAvailable,
    bool? PolicyEnabled,
    string? ExplorerMode,
    bool? IsEnabled,
    string? UnavailableReason = null);

public sealed record LsaProtectionBaseline(
    bool IsAvailable,
    int? RunAsPplRawValue,
    bool? IsEnabled,
    bool? IsUefiLocked,
    string? UnavailableReason = null);

/// <summary>Extended read-only Windows security posture baseline.</summary>
public sealed record ExtendedSecurityBaseline(
    DeviceGuardStatus DeviceGuard,
    BitLockerBaseline BitLocker,
    SmartScreenBaseline SmartScreen,
    LsaProtectionBaseline LsaProtection,
    DateTimeOffset ReadAtUtc);

/// <summary>Combined snapshot of advanced Defender audit and extended baseline readings.</summary>
public sealed record DefenderAdvancedSnapshot(
    DefenderExclusionAudit Exclusions,
    IReadOnlyList<AsrRuleStatus> AsrRules,
    bool AsrAvailable,
    bool AsrAccessDenied,
    CfaStatus Cfa,
    ExtendedSecurityBaseline Baseline,
    DateTimeOffset ReadAtUtc,
    string? AsrUnavailableReason = null);

public enum SecurityPresetLevel { Conservative, Balanced, Strict }

public enum SecurityChangeKind { AsrRule, ControlledFolderAccess, HardeningItem }

/// <summary>One planned, non-mutating change required to align with a target security preset.</summary>
public sealed record SecurityPresetChange(
    SecurityChangeKind Kind,
    string TargetId,
    string CurrentValue,
    string DesiredValue,
    bool RequiresElevation,
    string ReasonKey);

public sealed record SecurityPresetDiff(
    SecurityPresetLevel Preset,
    IReadOnlyList<SecurityPresetChange> Changes,
    IReadOnlyList<string> SkippedIds)
{
    public bool HasChanges => Changes.Count > 0;
}

public sealed record SecurityPresetSnapshot(
    IReadOnlyList<AsrRuleStatus> AsrRules,
    CfaStatus? CfaStatus,
    IReadOnlyDictionary<string, bool?> HardeningStates);

/// <summary>Describes one extended hardening control matching <see cref="HardeningCatalog"/> conventions.</summary>
public sealed record ExtendedHardeningDescriptor(
    string Id,
    HardeningScope Scope,
    string RegistryHive,
    string SubKey,
    string ValueName,
    int TargetDword,
    bool UsesDefender,
    string Category,
    SecurityPresetLevel MinimumPreset,
    string DocsUrl);

/// <summary>Extended home-PC hardening catalog for privacy, remote assistance, and legacy network protocols.</summary>
public static class ExtendedHardeningCatalog
{
    public const string PrivacyAdvertisingId = "privacy.advertising_id";
    public const string PrivacyClipboardCloud = "privacy.clipboard_cloud";
    public const string SystemRemoteAssistance = "system.remote_assistance";
    public const string NetworkLlmnr = "network.llmnr";
    public const string NetworkSmbv1 = "network.smbv1";

    public static IReadOnlyList<ExtendedHardeningDescriptor> All { get; } =
    [
        new(
            PrivacyAdvertisingId,
            HardeningScope.CurrentUser,
            "HKCU",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\AdvertisingInfo",
            "Enabled",
            TargetDword: 0,
            UsesDefender: false,
            Category: "privacy",
            MinimumPreset: SecurityPresetLevel.Conservative,
            DocsUrl: "https://learn.microsoft.com/en-us/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services"),
        new(
            PrivacyClipboardCloud,
            HardeningScope.Machine,
            "HKLM",
            @"SOFTWARE\Policies\Microsoft\Windows\System",
            "AllowCrossDeviceClipboard",
            TargetDword: 0,
            UsesDefender: false,
            Category: "privacy",
            MinimumPreset: SecurityPresetLevel.Balanced,
            DocsUrl: "https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-experience#allowclipboardhistory"),
        new(
            SystemRemoteAssistance,
            HardeningScope.Machine,
            "HKLM",
            @"SYSTEM\CurrentControlSet\Control\Remote Assistance",
            "fAllowToGetHelp",
            TargetDword: 0,
            UsesDefender: false,
            Category: "system",
            MinimumPreset: SecurityPresetLevel.Balanced,
            DocsUrl: "https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/msra"),
        new(
            NetworkLlmnr,
            HardeningScope.Machine,
            "HKLM",
            @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient",
            "EnableMulticast",
            TargetDword: 0,
            UsesDefender: false,
            Category: "network",
            MinimumPreset: SecurityPresetLevel.Strict,
            DocsUrl: "https://learn.microsoft.com/en-us/windows/security/operating-system-security/network-security/dns-security"),
        new(
            NetworkSmbv1,
            HardeningScope.Machine,
            "HKLM",
            @"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters",
            "SMB1",
            TargetDword: 0,
            UsesDefender: false,
            Category: "network",
            MinimumPreset: SecurityPresetLevel.Conservative,
            DocsUrl: "https://learn.microsoft.com/en-us/windows-server/storage/file-server/troubleshoot/detect-enable-and-disable-smbv1-v2-v3"),
    ];

    public static IReadOnlyList<HardeningDefinition> AllDefinitions { get; } =
        All.Select(d => new HardeningDefinition(d.Id, d.Scope, d.UsesDefender)).ToList();

    private static readonly Dictionary<string, ExtendedHardeningDescriptor> ById =
        All.ToDictionary(d => d.Id, StringComparer.Ordinal);

    public static bool IsValidId(string? id) => id is not null && ById.ContainsKey(id);

    public static ExtendedHardeningDescriptor? Find(string? id) =>
        id is not null && ById.TryGetValue(id, out var desc) ? desc : null;

    public static int TargetDwordFor(string id) =>
        Find(id)?.TargetDword ?? throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown extended hardening item ID.");

    public static bool IsHardenedRawValue(string id, bool hadValue, int? rawValue) => id switch
    {
        PrivacyAdvertisingId => hadValue && rawValue == 0,
        PrivacyClipboardCloud => hadValue && rawValue == 0,
        SystemRemoteAssistance => hadValue && rawValue == 0,
        NetworkLlmnr => hadValue && rawValue == 0,
        // SMBv1 is disabled by default on modern Windows when the key/value is absent or set to 0.
        NetworkSmbv1 => !hadValue || rawValue == 0,
        _ => false,
    };
}

/// <summary>Computes deterministic, read-only diffs between observed security posture and a target preset.</summary>
public static class SecurityPresetPlanner
{
    public static CfaMode TargetCfaModeFor(SecurityPresetLevel preset) => preset switch
    {
        SecurityPresetLevel.Conservative => CfaMode.Disabled,
        SecurityPresetLevel.Balanced => CfaMode.AuditMode,
        SecurityPresetLevel.Strict => CfaMode.Enabled,
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null),
    };

    public static SecurityPresetDiff ComputeDiff(SecurityPresetLevel preset, SecurityPresetSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var changes = new List<SecurityPresetChange>();
        var skipped = new List<string>();

        var statusByGuid = snapshot.AsrRules
            .Where(s => s?.Rule is not null)
            .GroupBy(s => s.Rule.Guid, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var rule in AsrCatalog.All.OrderBy(r => r.Id, StringComparer.Ordinal))
        {
            var desired = AsrCatalog.RecommendedModeFor(rule, preset);
            if (!statusByGuid.TryGetValue(rule.Guid, out var observed))
            {
                skipped.Add(rule.Id);
                continue;
            }

            if (observed.Mode == AsrRuleMode.Unknown)
            {
                skipped.Add(rule.Id);
                continue;
            }

            if (observed.Mode != desired)
            {
                changes.Add(new SecurityPresetChange(
                    SecurityChangeKind.AsrRule,
                    rule.Id,
                    observed.Mode.ToString(),
                    desired.ToString(),
                    RequiresElevation: true,
                    $"preset.asr.{preset.ToString().ToLowerInvariant()}"));
            }
        }

        var desiredCfa = TargetCfaModeFor(preset);
        if (snapshot.CfaStatus is not { IsAvailable: true } cfa || cfa.Mode == CfaMode.Unknown)
        {
            skipped.Add("defender.cfa");
        }
        else if (cfa.Mode != desiredCfa)
        {
            changes.Add(new SecurityPresetChange(
                SecurityChangeKind.ControlledFolderAccess,
                "defender.cfa",
                cfa.Mode.ToString(),
                desiredCfa.ToString(),
                RequiresElevation: true,
                $"preset.cfa.{preset.ToString().ToLowerInvariant()}"));
        }

        foreach (var desc in ExtendedHardeningCatalog.All.OrderBy(d => d.Id, StringComparer.Ordinal))
        {
            var shouldHarden = desc.MinimumPreset <= preset;
            if (!snapshot.HardeningStates.TryGetValue(desc.Id, out var isHardened) || isHardened is null)
            {
                skipped.Add(desc.Id);
                continue;
            }

            if (shouldHarden && isHardened == false)
            {
                changes.Add(new SecurityPresetChange(
                    SecurityChangeKind.HardeningItem,
                    desc.Id,
                    "Weak",
                    "Hardened",
                    RequiresElevation: desc.Scope == HardeningScope.Machine,
                    $"preset.hardening.{desc.Id}"));
            }
        }

        var orderedChanges = changes
            .OrderBy(c => c.Kind)
            .ThenBy(c => c.TargetId, StringComparer.Ordinal)
            .ToList();

        var orderedSkipped = skipped
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

        return new SecurityPresetDiff(preset, orderedChanges, orderedSkipped);
    }
}

public enum DefenderPolicyChangeStatus
{
    Applied,
    Restored,
    AlreadyInState,
    InvalidInput,
    BackupFailed,
    AccessDenied,
    TamperProtected,
    VerifyFailed,
    Unavailable,
    Failed,
}

public sealed record DefenderPolicyBackupRecord(
    string SchemaVersion,
    string PolicyKind,
    string TargetId,
    bool HadPriorValue,
    string? PriorValue,
    DateTimeOffset RecordedAtUtc,
    string? Detail = null);

public sealed record DefenderPolicyChangeResult(
    DefenderPolicyChangeStatus Status,
    string TargetId,
    string? ExpectedValue = null,
    string? ObservedValue = null,
    string? BackupPath = null,
    string? ErrorMessage = null);

/// <summary>Read-only contract for querying advanced Microsoft Defender and Windows security baseline posture.</summary>
public interface IDefenderAdvancedReader
{
    Task<DefenderExclusionAudit> ReadExclusionsAsync(CancellationToken cancel = default);
    Task<IReadOnlyList<AsrRuleStatus>> ReadAsrRulesAsync(CancellationToken cancel = default);
    Task<CfaStatus> ReadCfaStatusAsync(CancellationToken cancel = default);
    Task<ExtendedSecurityBaseline> ReadExtendedBaselineAsync(CancellationToken cancel = default);
    Task<DefenderAdvancedSnapshot> ReadAllAsync(CancellationToken cancel = default);
}

/// <summary>Write contract for applying Defender policy changes with backup-before-write, read-back verify, and rollback.</summary>
public interface IDefenderPolicyWriter
{
    Task<DefenderPolicyChangeResult> SetAsrRuleModeAsync(string ruleGuid, AsrRuleMode mode, CancellationToken cancel = default);
    Task<DefenderPolicyChangeResult> SetCfaModeAsync(CfaMode mode, CancellationToken cancel = default);
    Task<DefenderPolicyChangeResult> AddCfaProtectedFolderAsync(string folderPath, CancellationToken cancel = default);
    Task<DefenderPolicyChangeResult> RemoveCfaProtectedFolderAsync(string folderPath, CancellationToken cancel = default);
    Task<DefenderPolicyChangeResult> AddCfaAllowedAppAsync(string executablePath, CancellationToken cancel = default);
    Task<DefenderPolicyChangeResult> RemoveCfaAllowedAppAsync(string executablePath, CancellationToken cancel = default);
    Task<DefenderPolicyChangeResult> RemoveExclusionAsync(DefenderExclusionKind kind, string value, CancellationToken cancel = default);
    Task<DefenderPolicyChangeResult> RollbackFromBackupAsync(string backupPath, CancellationToken cancel = default);
}
