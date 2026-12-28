namespace OpenPCManager.Core.Security;

/// <summary>
/// Supported antivirus and heuristic scan engines.
/// Microsoft Defender is the default primary engine; all other engines are strictly optional.
/// </summary>
public enum ScanEngineKind
{
    Defender,
    LokiRs,
    SylvodeSd,
    ClamAv,
    YaraX,
    PeHeuristic,
}

/// <summary>
/// Execution mode for security scans. Always defaults to <see cref="DefenderOnly"/>.
/// </summary>
public enum MultiEngineScanMode
{
    DefenderOnly = 0,
    MultiEngine = 1,
}

/// <summary>
/// Guided installation/provisioning method for an engine.
/// </summary>
public enum EngineInstallMethod
{
    BuiltIn,
    WinGet,
    ScoopCommand,
    ReleaseArchiveImport,
}

/// <summary>
/// Static catalog descriptor for a supported scan engine.
/// </summary>
public sealed record ExternalEngineDescriptor(
    ScanEngineKind Kind,
    string Id,
    string DisplayName,
    string License,
    bool IsRecommendedSecondary,
    bool IsOutOfProcessCliOnly,
    IReadOnlyList<string> ExecutableNames,
    string? OfficialDownloadUrl,
    string? WinGetPackageId,
    string? ScoopInstallCommand,
    IReadOnlyList<EngineInstallMethod> SupportedInstallMethods,
    string Description);

/// <summary>
/// Hardcoded catalog of optional external engines and built-in advisory scanners.
/// All external download references are official HTTPS URLs only.
/// </summary>
public static class ExternalEngineCatalog
{
    public const MultiEngineScanMode DefaultMode = MultiEngineScanMode.DefenderOnly;

    public const string LokiRsDownloadUrl = "https://github.com/Neo23x0/Loki-RS/releases/latest";
    public const string SylvodeSdDownloadUrl = "https://github.com/sylvode/sd/releases/latest";
    public const string SylvodeSdScoopCommand = "scoop bucket add sylvode https://github.com/sylvode/scoop-bucket && scoop install sd";
    public const string ClamAvDownloadUrl = "https://www.clamav.net/downloads";
    public const string ClamAvWinGetId = "Cisco.ClamAV";
    public const string YaraXDownloadUrl = "https://github.com/VirusTotal/yara-x/releases/latest";

    public static ExternalEngineDescriptor LokiRs { get; } = new(
        Kind: ScanEngineKind.LokiRs,
        Id: "loki-rs",
        DisplayName: "Loki-RS",
        License: "GPL-3.0",
        IsRecommendedSecondary: true,
        IsOutOfProcessCliOnly: true,
        ExecutableNames: ["loki-rs.exe", "loki.exe"],
        OfficialDownloadUrl: LokiRsDownloadUrl,
        WinGetPackageId: null,
        ScoopInstallCommand: null,
        SupportedInstallMethods: [EngineInstallMethod.ReleaseArchiveImport],
        Description: "Recommended secondary IOC/YARA scanner powered by YARA-X and YARA-Forge Core.");

    public static ExternalEngineDescriptor SylvodeSd { get; } = new(
        Kind: ScanEngineKind.SylvodeSd,
        Id: "sylvode-sd",
        DisplayName: "Sylvode SD",
        License: "MIT/Apache-2.0",
        IsRecommendedSecondary: false,
        IsOutOfProcessCliOnly: true,
        ExecutableNames: ["sd.exe"],
        OfficialDownloadUrl: SylvodeSdDownloadUrl,
        WinGetPackageId: null,
        ScoopInstallCommand: SylvodeSdScoopCommand,
        SupportedInstallMethods: [EngineInstallMethod.ScoopCommand, EngineInstallMethod.ReleaseArchiveImport],
        Description: "Optional fast Rust-based malware scanner invoked strictly in read-only mode.");

    public static ExternalEngineDescriptor ClamAv { get; } = new(
        Kind: ScanEngineKind.ClamAv,
        Id: "clamav",
        DisplayName: "ClamAV (CLI)",
        License: "GPL-2.0-only",
        IsRecommendedSecondary: false,
        IsOutOfProcessCliOnly: true,
        ExecutableNames: ["clamscan.exe"],
        OfficialDownloadUrl: ClamAvDownloadUrl,
        WinGetPackageId: ClamAvWinGetId,
        ScoopInstallCommand: null,
        SupportedInstallMethods: [EngineInstallMethod.WinGet, EngineInstallMethod.ReleaseArchiveImport],
        Description: "Optional standalone clamscan.exe CLI invoked out-of-process only (never linked in-process) in read-only mode.");

    public static ExternalEngineDescriptor YaraX { get; } = new(
        Kind: ScanEngineKind.YaraX,
        Id: "yara-x",
        DisplayName: "YARA-X",
        License: "BSD-3-Clause",
        IsRecommendedSecondary: false,
        IsOutOfProcessCliOnly: true,
        ExecutableNames: ["yr.exe"],
        OfficialDownloadUrl: YaraXDownloadUrl,
        WinGetPackageId: null,
        ScoopInstallCommand: null,
        SupportedInstallMethods: [EngineInstallMethod.ReleaseArchiveImport],
        Description: "Optional VirusTotal YARA-X CLI rule scanner executed against user-provided rule sets.");

    public static ExternalEngineDescriptor PeHeuristic { get; } = new(
        Kind: ScanEngineKind.PeHeuristic,
        Id: "pe-heuristic",
        DisplayName: "PE Heuristic Scorer",
        License: "GPL-3.0-or-later",
        IsRecommendedSecondary: false,
        IsOutOfProcessCliOnly: false,
        ExecutableNames: [],
        OfficialDownloadUrl: null,
        WinGetPackageId: null,
        ScoopInstallCommand: null,
        SupportedInstallMethods: [EngineInstallMethod.BuiltIn],
        Description: "Built-in zero-dependency pure-managed advisory PE heuristic scorer.");

    /// <summary>All optional and built-in secondary engines.</summary>
    public static IReadOnlyList<ExternalEngineDescriptor> All { get; } =
    [
        LokiRs,
        SylvodeSd,
        ClamAv,
        YaraX,
        PeHeuristic,
    ];

    /// <summary>External CLI engines that can be imported via archive or binary.</summary>
    public static IReadOnlyList<ExternalEngineDescriptor> ImportableExternal { get; } =
    [
        LokiRs,
        SylvodeSd,
        ClamAv,
        YaraX,
    ];

    public static bool TryGet(ScanEngineKind kind, out ExternalEngineDescriptor? descriptor)
    {
        descriptor = kind switch
        {
            ScanEngineKind.LokiRs => LokiRs,
            ScanEngineKind.SylvodeSd => SylvodeSd,
            ScanEngineKind.ClamAv => ClamAv,
            ScanEngineKind.YaraX => YaraX,
            ScanEngineKind.PeHeuristic => PeHeuristic,
            _ => null,
        };
        return descriptor is not null;
    }

    public static ExternalEngineDescriptor GetRequired(ScanEngineKind kind) =>
        TryGet(kind, out var descriptor) && descriptor is not null
            ? descriptor
            : throw new ArgumentOutOfRangeException(nameof(kind), kind, "No external engine descriptor exists for this engine kind.");

    public static string GetEngineId(ScanEngineKind kind) => kind switch
    {
        ScanEngineKind.Defender => "defender",
        ScanEngineKind.LokiRs => LokiRs.Id,
        ScanEngineKind.SylvodeSd => SylvodeSd.Id,
        ScanEngineKind.ClamAv => ClamAv.Id,
        ScanEngineKind.YaraX => YaraX.Id,
        ScanEngineKind.PeHeuristic => PeHeuristic.Id,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown scan engine kind."),
    };
}

/// <summary>Availability probe outcome for a scan engine.</summary>
public sealed record EngineAvailability(
    ScanEngineKind Kind,
    bool IsAvailable,
    string? ExecutablePath = null,
    string? Version = null,
    string? Detail = null,
    string? RulesPath = null);

/// <summary>Normalized severity rating across scan engines.</summary>
public enum EngineFindingSeverity
{
    Info = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4,
}

/// <summary>Single read-only detection or advisory finding emitted by a scan engine.</summary>
public sealed record EngineScanFinding(
    ScanEngineKind Engine,
    EngineFindingSeverity Severity,
    string TargetPath,
    string RuleOrSignature,
    string Message,
    int? Score = null,
    IReadOnlyList<string>? Reasons = null,
    bool IsAdvisoryOnly = false);

/// <summary>Execution outcome for a single engine inside a scan run.</summary>
public enum EngineRunStatus
{
    Completed,
    Unavailable,
    Skipped,
    TimedOut,
    Cancelled,
    Failed,
}

/// <summary>Outcome report produced by one engine adapter.</summary>
public sealed record EngineRunReport(
    ScanEngineKind Engine,
    EngineRunStatus Status,
    int ExitCode,
    IReadOnlyList<EngineScanFinding> Findings,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    string? Detail = null,
    bool OutputTruncated = false);

/// <summary>Aggregated read-only report returned by <see cref="IMultiEngineOrchestrator"/>.</summary>
public sealed record MultiEngineScanReport(
    MultiEngineScanMode Mode,
    string TargetPath,
    IReadOnlyList<EngineRunReport> EngineReports,
    IReadOnlyList<EngineScanFinding> Findings,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    string? Note = null)
{
    public int TotalFindings => Findings.Count;
    public bool AnyEngineFailed => EngineReports.Any(r => r.Status is EngineRunStatus.Failed or EngineRunStatus.TimedOut);
    public bool HasHighOrCritical => Findings.Any(f => f.Severity is EngineFindingSeverity.High or EngineFindingSeverity.Critical);
}

/// <summary>
/// Extracted pure-managed PE structural features fed into <see cref="IPeRiskScorer"/>.
/// Designed to support both <see cref="PeHeuristicScorer"/> and future EMBER2024 ONNX/LightGBM plugins.
/// </summary>
public sealed record PeFeatureInput(
    double MaxSectionEntropy,
    double OverallEntropy,
    IReadOnlyList<string> SectionNames,
    IReadOnlyList<string> ImportedApis,
    bool? IsSigned = null,
    bool IsSignatureTrusted = false,
    long FileSizeBytes = 0,
    bool Is64Bit = false,
    bool IsDll = false);

/// <summary>Advisory risk score output from <see cref="IPeRiskScorer"/>.</summary>
public sealed record PeRiskScoreResult(
    int Score,
    string Level,
    IReadOnlyList<string> ReasonKeys,
    bool IsAdvisoryOnly = true);

/// <summary>
/// Extensibility interface for PE risk scoring plugins (e.g. heuristic rules or future EMBER2024 ONNX/LightGBM models).
/// </summary>
public interface IPeRiskScorer
{
    string ScorerId { get; }
    PeRiskScoreResult Score(PeFeatureInput features);
}

/// <summary>
/// Built-in zero-dependency pure-managed advisory PE heuristic scorer.
/// Evaluates Shannon entropy, packer section names, suspicious Win32 API import combinations,
/// and offline signature trust state. Scores are strictly advisory and never authorize auto-deletion.
/// </summary>
public sealed class PeHeuristicScorer : IPeRiskScorer
{
    public const double HighEntropyThreshold = 7.2;
    public const double VeryHighEntropyThreshold = 7.6;

    private static readonly string[] SuspiciousSectionPrefixes =
    [
        "UPX0",
        "UPX1",
        "UPX2",
        ".vmp",
        ".themida",
        ".enigma",
        ".aspack",
        ".petite",
        ".mpress",
    ];

    public string ScorerId => "pe-heuristic-v1";

    public PeRiskScoreResult Score(PeFeatureInput features)
    {
        ArgumentNullException.ThrowIfNull(features);

        var score = 0;
        var reasons = new List<string>(8);

        // 1. Shannon entropy (packing / encryption indicator).
        var peakEntropy = Math.Max(features.MaxSectionEntropy, features.OverallEntropy);
        if (peakEntropy > VeryHighEntropyThreshold)
        {
            score += 35;
            reasons.Add("entropy.very_high");
        }
        else if (peakEntropy > HighEntropyThreshold)
        {
            score += 25;
            reasons.Add("entropy.high");
        }

        // 2. Known packer / protector section names.
        var matchedSections = 0;
        if (features.SectionNames is { Count: > 0 })
        {
            foreach (var rawName in features.SectionNames)
            {
                if (string.IsNullOrWhiteSpace(rawName))
                {
                    continue;
                }

                var name = rawName.Trim();
                if (IsSuspiciousSectionName(name))
                {
                    matchedSections++;
                    var normalizedKey = name.TrimStart('.').ToLowerInvariant();
                    var key = $"section.{normalizedKey}";
                    if (!reasons.Contains(key, StringComparer.Ordinal))
                    {
                        reasons.Add(key);
                    }
                }
            }
        }

        if (matchedSections > 0)
        {
            score += Math.Min(30, 15 + ((matchedSections - 1) * 10));
        }

        // 3. Suspicious Win32 API import combinations.
        if (features.ImportedApis is { Count: > 0 })
        {
            var apis = new HashSet<string>(features.ImportedApis, StringComparer.OrdinalIgnoreCase);

            var hasAllocEx = apis.Contains("VirtualAllocEx");
            var hasWriteMem = apis.Contains("WriteProcessMemory");
            var hasRemoteThread = apis.Contains("CreateRemoteThread")
                || apis.Contains("CreateRemoteThreadEx")
                || apis.Contains("NtCreateThreadEx")
                || apis.Contains("RtlCreateUserThread");
            if (hasAllocEx && hasWriteMem && hasRemoteThread)
            {
                score += 35;
                reasons.Add("api.process_injection_triad");
            }
            else if (hasAllocEx && hasWriteMem)
            {
                score += 15;
                reasons.Add("api.remote_memory_write");
            }

            var hasKeyState = apis.Contains("GetAsyncKeyState") || apis.Contains("GetKeyboardState");
            var hasHook = apis.Contains("SetWindowsHookEx")
                || apis.Contains("SetWindowsHookExA")
                || apis.Contains("SetWindowsHookExW");
            if (hasKeyState && hasHook)
            {
                score += 30;
                reasons.Add("api.keylogging_hook_pair");
            }

            var hasLocalAlloc = apis.Contains("VirtualAlloc");
            var hasProtect = apis.Contains("VirtualProtect");
            var hasCreateThread = apis.Contains("CreateThread");
            if (hasLocalAlloc && hasProtect && hasCreateThread)
            {
                score += 20;
                reasons.Add("api.in_process_loader_triad");
            }

            var hasUnmap = apis.Contains("NtUnmapViewOfSection") || apis.Contains("ZwUnmapViewOfSection");
            var hasContext = apis.Contains("SetThreadContext") || apis.Contains("ResumeThread");
            if (hasUnmap && hasContext)
            {
                score += 25;
                reasons.Add("api.process_hollowing_pair");
            }
        }

        // 4. Offline Authenticode signature weight.
        if (features.IsSigned == true && !features.IsSignatureTrusted)
        {
            score += 25;
            reasons.Add("signature.untrusted");
        }
        else if (features.IsSigned == false)
        {
            score += 10;
            reasons.Add("signature.unsigned");
        }

        var clamped = Math.Clamp(score, 0, 100);
        var level = clamped switch
        {
            >= 75 => "Critical",
            >= 50 => "High",
            >= 25 => "Medium",
            _ => "Low",
        };

        return new PeRiskScoreResult(clamped, level, reasons, IsAdvisoryOnly: true);
    }

    public static bool IsSuspiciousSectionName(string? sectionName)
    {
        if (string.IsNullOrWhiteSpace(sectionName))
        {
            return false;
        }

        var trimmed = sectionName.Trim();
        foreach (var prefix in SuspiciousSectionPrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Computes base-2 Shannon entropy in bits per byte (range 0.0 to 8.0).</summary>
    public static double CalculateShannonEntropy(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return 0.0;
        }

        Span<int> counts = stackalloc int[256];
        foreach (var b in data)
        {
            counts[b]++;
        }

        double entropy = 0.0;
        double total = data.Length;
        for (var i = 0; i < 256; i++)
        {
            var count = counts[i];
            if (count == 0)
            {
                continue;
            }

            var p = count / total;
            entropy -= p * Math.Log2(p);
        }

        return entropy;
    }
}

/// <summary>Status of an opt-in SHA-256 hash-only reputation query.</summary>
public enum HashReputationStatus
{
    OfflineRefused,
    InvalidHash,
    Found,
    NotFound,
    Error,
    Cancelled,
}

/// <summary>Result of a SHA-256 hash-only reputation lookup. Raw files are never uploaded.</summary>
public sealed record HashReputationResult(
    HashReputationStatus Status,
    string Sha256,
    string? Provider = null,
    int? Positives = null,
    int? TotalEngines = null,
    string? Detail = null,
    DateTimeOffset? CheckedAtUtc = null);

/// <summary>Opt-in SHA-256 hash-only reputation client. Implementations must never upload file contents or paths.</summary>
public interface IHashReputationClient
{
    bool IsConfigured => true;

    Task<HashReputationResult> LookupSha256Async(
        string sha256Hex,
        bool allowOnlineLookup = false,
        CancellationToken cancel = default);
}

/// <summary>Read-only scan adapter for a single engine.</summary>
public interface IScanEngineAdapter
{
    ScanEngineKind Kind { get; }
    EngineAvailability CheckAvailability();
    Task<EngineRunReport> ScanAsync(string targetPath, CancellationToken cancel = default);
}

/// <summary>Orchestrates one or more read-only scan engines, defaulting to <see cref="MultiEngineScanMode.DefenderOnly"/>.</summary>
public interface IMultiEngineOrchestrator
{
    MultiEngineScanMode DefaultMode { get; }
    Task<MultiEngineScanReport> ScanAsync(
        string targetPath,
        MultiEngineScanMode mode = MultiEngineScanMode.DefenderOnly,
        IReadOnlyCollection<ScanEngineKind>? selectedEngines = null,
        CancellationToken cancel = default);
}

/// <summary>Result of importing a local engine archive or executable binary.</summary>
public sealed record EngineImportResult(
    bool Succeeded,
    ScanEngineKind Kind,
    string? InstalledDirectory = null,
    string? ExecutablePath = null,
    int FilesExtracted = 0,
    long BytesExtracted = 0,
    string? Error = null,
    OpenPCManager.Core.Uninstall.AuthenticodeStatus? SignatureStatus = null);

/// <summary>Detects installed optional scan engines and performs safe offline archive/binary imports.</summary>
public interface IEngineSetupManager
{
    IReadOnlyList<EngineAvailability> DetectAll(IReadOnlyDictionary<ScanEngineKind, string>? customPaths = null);
    EngineAvailability Detect(ScanEngineKind kind, string? customPath = null);
    EngineImportResult ImportEngineArchiveOrBinary(ScanEngineKind kind, string sourcePath, string? targetBaseDirectory = null);
    string[] BuildClamAvWinGetInstallArgs(bool acceptPackageAgreements = false, bool acceptSourceAgreements = false);
    string? GetOfficialDownloadUrl(ScanEngineKind kind);
    string? GetScoopInstallCommand(ScanEngineKind kind);
}
