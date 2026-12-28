using System.Text.RegularExpressions;

namespace OpenPCManager.Core.Scan;

public enum RulePackStatus
{
    Ok,
    BuiltIn,
    UpToDate,
    InvalidFormat,
    TooLarge,
    UntrustedKey,
    InvalidSignature,
    Expired,
    FutureDated,
    Downgrade,
    UnsupportedContent,
    UnsafeTarget,
    NetworkDisabled,
    NetworkFailed,
    Busy,
    IoError,
}

public sealed record RulePackEnvelope(
    int SchemaVersion,
    string Algorithm,
    string KeyId,
    string PayloadBase64,
    string SignatureBase64);

public sealed record RulePackChoice(
    string Entry,
    string Id,
    Risk Risk,
    bool NeedsNetwork,
    CleanAction Action = CleanAction.Delete,
    int MinAgeDays = 0);

public sealed record RulePackPayload(
    int SchemaVersion,
    int Revision,
    string RulesVersion,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string? MinAppVersion,
    IReadOnlyList<RulePackChoice> Choices,
    string Winapp2Ini);

public sealed record RulePackMetadata(
    string KeyId,
    int Revision,
    string RulesVersion,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    int PackRuleCount,
    string PayloadSha256);

public sealed record VerifiedRulePack(RulePackMetadata Metadata, IReadOnlyList<ScanRule> PackRules);

public sealed record RulePackVerificationResult(RulePackStatus Status, VerifiedRulePack? Pack = null, string? Detail = null);

public sealed record ActiveRuleSet(
    IReadOnlyList<ScanRule> Rules,
    string RulesVersion,
    RulePackMetadata? ActivePack,
    RulePackStatus FallbackStatus = RulePackStatus.BuiltIn);

public sealed record RulePackFetchResult(
    bool Ok,
    byte[]? EnvelopeBytes,
    RulePackStatus FailureStatus = RulePackStatus.Ok,
    string? Detail = null);

public interface IRulePackFetcher
{
    Task<RulePackFetchResult> FetchAsync(Uri feedUri, CancellationToken cancel = default);
}

public delegate bool StrictWinapp2RuleParser(
    string winapp2Ini,
    IReadOnlyList<RulePackChoice> choices,
    out IReadOnlyList<ScanRule> rules,
    out string? error);

public static partial class RulePackPolicy
{
    public const int EnvelopeSchemaVersion = 1;
    public const int PayloadSchemaVersion = 1;
    public const string SignatureAlgorithm = "ECDSA-P256-SHA256";
    public const string DomainPrefix = "openPCManager-rule-pack-v1\n";
    public const int MaxEnvelopeBytes = 1024 * 1024;
    public const int MaxPayloadBytes = 768 * 1024;
    public const int BuiltInRevision = 6;
    public const int MaxChoices = 200;
    public const int MaxMinAgeDays = 3650;
    public const string OfficialFeedUrl = "https://raw.githubusercontent.com/web-casa/openPCManager/main/rules/rule-pack.opcm-rules.json";
    public const string DefaultKeyId = "openpcmanager-rules-v1";

    // Public verification key only (NIST P-256 SPKI PEM). The corresponding signing key is never stored in this repo.
    public const string DefaultPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEnKbxoSJjCTL0g8PpStKfKPvg4clL
        +RfFVvQHzboHw2iEal9f+0FBwadElHqGYcvNGwfj2AZQbLL/uYaaFYmj5g==
        -----END PUBLIC KEY-----
        """;

    public static IReadOnlyDictionary<string, string> DefaultTrustedKeys { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [DefaultKeyId] = DefaultPublicKeyPem,
        };

    private static readonly string[] AllowedRoots = ["%LocalAppData%", "%AppData%", "%UserProfile%"];

    private static readonly HashSet<string> SensitiveNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "openPCManager",
        "WeChat Files",
        "Tencent Files",
        "tdata",
        ".ssh",
        ".gnupg",
        ".git",
        "Documents",
        "Desktop",
        "Downloads",
        "Pictures",
        "Videos",
        "Music",
        "Favorites",
        "Saved Games",
        "Contacts",
        "OneDrive",
        "Cookies",
        "Login Data",
        "Bookmarks",
        "Web Data",
        "History",
        "Passwords",
        "Keychains",
        "Sessions",
        "Local Storage",
        "IndexedDB",
        "ChatStorage",
        "Credentials",
        "Protect",
        "Crypto",
        "Vault",
        "LocalState",
        "Settings",
        "System32",
    };

    private static readonly string[] BroadProtectedRoots =
    [
        @"%LocalAppData%\Microsoft\Edge\User Data",
        @"%LocalAppData%\Google\Chrome\User Data",
        @"%LocalAppData%\BraveSoftware\Brave-Browser\User Data",
        @"%LocalAppData%\Vivaldi\User Data",
        @"%LocalAppData%\Opera Software",
        @"%LocalAppData%\Arc\User Data",
        @"%LocalAppData%\Mozilla\Firefox\Profiles",
        @"%AppData%\Mozilla\Firefox\Profiles",
    ];

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeRuleIdRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeRulesVersionRegex();

    public static bool IsSafeRuleId(string? id) =>
        !string.IsNullOrEmpty(id) && SafeRuleIdRegex().IsMatch(id);

    public static bool IsSafeRulesVersion(string? version) =>
        !string.IsNullOrEmpty(version) && SafeRulesVersionRegex().IsMatch(version);

    public static bool IsSafeFeedUri(Uri? uri) =>
        uri is { IsAbsoluteUri: true, IsLoopback: false }
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(uri.UserInfo);

    public static bool IsSafeRuleTarget(ScanTarget target)
    {
        if (target is null || string.IsNullOrWhiteSpace(target.Root) || string.IsNullOrWhiteSpace(target.Pattern))
        {
            return false;
        }

        var root = target.Root.Trim().TrimEnd('\\');
        var segments = root.Split('\\');
        if (segments.Length < 2 || !AllowedRoots.Contains(segments[0], StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!ScanRules.NamesEnough(segments[1]))
        {
            return false;
        }

        for (var i = 1; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (seg.Length == 0 || seg is "." or ".." || seg.IndexOfAny(['/', ':', '%']) >= 0 || MatchesSensitiveName(seg))
            {
                return false;
            }
        }

        // Disallow broad recursive rules directly at browser profile roots or sensitive subtrees.
        if (target.Recurse)
        {
            foreach (var broadRoot in BroadProtectedRoots)
            {
                if (string.Equals(root, broadRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        var patternParts = target.Pattern.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (patternParts.Length == 0)
        {
            return false;
        }

        foreach (var part in patternParts)
        {
            if (part.Length == 0 || part.IndexOfAny(['\\', '/', ':', '"', '<', '>', '%']) >= 0)
            {
                return false;
            }

            if (part != "*" && MatchesSensitiveName(part))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesSensitiveName(string segmentOrPattern)
    {
        if (SensitiveNames.Contains(segmentOrPattern))
        {
            return true;
        }

        if (segmentOrPattern.IndexOfAny(['*', '?']) < 0)
        {
            return false;
        }

        var regex = "^" + Regex.Escape(segmentOrPattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        foreach (var sensitive in SensitiveNames)
        {
            if (Regex.IsMatch(sensitive, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return true;
            }
        }

        return false;
    }
}
