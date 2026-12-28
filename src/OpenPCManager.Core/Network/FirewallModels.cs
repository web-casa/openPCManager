using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenPCManager.Core.Network;

public enum FirewallProfileKind
{
    Domain,
    Private,
    Public,
}

public enum FirewallDirection
{
    Inbound,
    Outbound,
}

public enum FirewallAction
{
    Allow,
    Block,
}

public enum FirewallRiskLevel
{
    None,
    Low,
    Medium,
    High,
}

public sealed record FirewallProfileStatus(
    FirewallProfileKind Profile,
    bool Enabled,
    FirewallAction DefaultInboundAction,
    FirewallAction DefaultOutboundAction,
    bool NotificationsDisabled,
    bool BlockAllInboundTraffic);

public sealed record FirewallRuleEntry(
    string Name,
    string Description,
    string Group,
    string? ApplicationName,
    string? ServiceName,
    string Protocol,
    string LocalPorts,
    string RemotePorts,
    string LocalAddresses,
    string RemoteAddresses,
    FirewallDirection Direction,
    FirewallAction Action,
    bool Enabled,
    IReadOnlyList<FirewallProfileKind> Profiles,
    bool IsProtected = false,
    FirewallRiskLevel RiskLevel = FirewallRiskLevel.None,
    string? RiskReason = null);

public sealed record FirewallAuditSnapshot(
    DateTimeOffset CapturedAtUtc,
    bool Readable,
    bool HasElevatedAccess,
    IReadOnlyList<FirewallProfileStatus> Profiles,
    IReadOnlyList<FirewallRuleEntry> Rules,
    int TotalRuleCount,
    bool Truncated,
    string? Error = null,
    int TotalHighRiskCount = -1,
    int TotalMediumRiskCount = -1);

public sealed record FirewallRuleBackupEntry(
    string RuleName,
    string? ApplicationName,
    string? Group,
    FirewallDirection Direction,
    bool OriginalEnabled,
    DateTimeOffset BackedUpAtUtc);

public sealed record FirewallToggleResult(
    bool Succeeded,
    string RuleName,
    bool? AppliedEnabled,
    bool RefusedProtected = false,
    bool Verified = false,
    string? Error = null);

public interface IFirewallReadOnlyReader
{
    Task<FirewallAuditSnapshot> AuditAsync(int maxRules = FirewallPolicy.DefaultMaxRules, CancellationToken cancellationToken = default);
}

public interface IFirewallAuditor : IFirewallReadOnlyReader
{
    Task<FirewallToggleResult> SetRuleEnabledAsync(string ruleName, bool enabled, CancellationToken cancellationToken = default);
    Task<FirewallToggleResult> RestoreRuleAsync(string ruleName, CancellationToken cancellationToken = default);
}

/// <summary>
/// Thread-safe atomic JSON store preserving original firewall rule Enabled states before toggling.
/// </summary>
public sealed class FirewallBackupStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly Lock _gate = new();

    public FirewallBackupStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Backup store path cannot be empty.", nameof(path));
        }

        _path = path;
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager",
        "firewall-backups.json");

    public IReadOnlyList<FirewallRuleBackupEntry> LoadAll()
    {
        lock (_gate)
        {
            return LoadCore();
        }
    }

    public FirewallRuleBackupEntry? Get(string ruleName)
    {
        if (string.IsNullOrWhiteSpace(ruleName))
        {
            return null;
        }

        lock (_gate)
        {
            return LoadCore().FirstOrDefault(e => string.Equals(e.RuleName, ruleName, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Stores the original state only if no backup exists yet for <paramref name="entry"/>.</summary>
    public bool SaveOriginalIfAbsent(FirewallRuleBackupEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.RuleName))
        {
            return false;
        }

        lock (_gate)
        {
            var list = LoadCore();
            if (list.Any(e => string.Equals(e.RuleName, entry.RuleName, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            list.Add(entry with { BackedUpAtUtc = entry.BackedUpAtUtc.ToUniversalTime() });
            return SaveCore(list);
        }
    }

    /// <summary>Inserts or replaces a backup entry atomically.</summary>
    public bool Save(FirewallRuleBackupEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.RuleName))
        {
            return false;
        }

        lock (_gate)
        {
            var list = LoadCore();
            list.RemoveAll(e => string.Equals(e.RuleName, entry.RuleName, StringComparison.OrdinalIgnoreCase));
            list.Add(entry with { BackedUpAtUtc = entry.BackedUpAtUtc.ToUniversalTime() });
            return SaveCore(list);
        }
    }

    public bool Remove(string ruleName)
    {
        if (string.IsNullOrWhiteSpace(ruleName))
        {
            return false;
        }

        lock (_gate)
        {
            var list = LoadCore();
            var removed = list.RemoveAll(e => string.Equals(e.RuleName, ruleName, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
            {
                return false;
            }

            return SaveCore(list);
        }
    }

    public bool Clear()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_path))
                {
                    File.Delete(_path);
                }

                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private List<FirewallRuleBackupEntry> LoadCore()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return [];
            }

            var raw = File.ReadAllText(_path);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return [];
            }

            var parsed = JsonSerializer.Deserialize<List<FirewallRuleBackupEntry>>(raw, JsonOptions);
            return parsed?.Where(static e => e is not null && !string.IsNullOrWhiteSpace(e.RuleName)).ToList() ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return [];
        }
    }

    private bool SaveCore(List<FirewallRuleBackupEntry> entries)
    {
        var temp = _path + ".tmp";
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var payload = JsonSerializer.SerializeToUtf8Bytes(entries, JsonOptions);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(payload);
                stream.Flush(flushToDisk: true);
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(temp, _path, overwrite: true);
                    return true;
                }
                catch (Exception e) when (attempt < 10 && e is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (Exception cleanupEx) when (cleanupEx is IOException or UnauthorizedAccessException)
            {
            }

            return false;
        }
    }
}

/// <summary>
/// Safety allowlist and exposure risk classifier for Windows Firewall rules.
/// </summary>
public static class FirewallPolicy
{
    public const int DefaultMaxRules = 1000;
    public const int ProfileBitDomain = 1;
    public const int ProfileBitPrivate = 2;
    public const int ProfileBitPublic = 4;

    private static readonly string[] ProtectedGroups =
    [
        "Core Networking",
        "Core Networking Diagnostics",
        "Windows Update",
        "Delivery Optimization",
        "Windows Defender",
        "Windows Defender Firewall",
        "Microsoft Defender",
        "Microsoft Defender Antivirus",
        "Windows Firewall",
        "DNS",
        "DNS Client",
        "DHCP",
        "DHCP Client",
        "DHCP Server",
        "Loopback",
        "AppContainer Loopback",
        "mDNS",
        "Netlogon",
        "Base Filtering Engine",
        "@FirewallAPI.dll,-25000",
        "@%SystemRoot%\\system32\\FirewallAPI.dll,-25000",
    ];

    private static readonly string[] ProtectedNamePrefixes =
    [
        "CoreNet-",
        "Core Networking",
        "Windows Update",
        "Delivery Optimization",
        "Windows Defender",
        "Microsoft Defender",
        "Windows Firewall",
        "MDNS-",
        "mDNS",
        "DHCP",
        "DNS Client",
        "DNS Server",
        "DNS-",
        "Loopback",
        "Netlogon",
    ];

    private static readonly HashSet<string> ProtectedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "BFE",
        "CryptSvc",
        "Dhcp",
        "Dnscache",
        "DoSvc",
        "EventLog",
        "LanmanWorkstation",
        "lmhosts",
        "mpssvc",
        "Netlogon",
        "NlaSvc",
        "nsi",
        "RpcSs",
        "TrustedInstaller",
        "WaaSMedicSvc",
        "WinDefend",
        "wuauserv",
        "BITS",
    };

    private static readonly string[] ProtectedExecutableNames =
    [
        "MsMpEng.exe",
        "NisSrv.exe",
        "MpDefenderCoreService.exe",
        "MsSense.exe",
    ];

    public static bool IsProtectedRule(FirewallRuleEntry rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return IsProtectedRule(rule.Name, rule.Group, rule.ServiceName, rule.ApplicationName);
    }

    public static bool IsProtectedRule(
        string? name,
        string? group,
        string? serviceName = null,
        string? applicationName = null)
    {
        var grp = group?.Trim() ?? string.Empty;
        if (grp.Length > 0)
        {
            foreach (var protectedGroup in ProtectedGroups)
            {
                if (grp.Equals(protectedGroup, StringComparison.OrdinalIgnoreCase)
                    || grp.StartsWith(protectedGroup + " ", StringComparison.OrdinalIgnoreCase)
                    || grp.StartsWith(protectedGroup + "-", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        var svc = serviceName?.Trim() ?? string.Empty;
        if (svc.Length > 0 && ProtectedServices.Contains(svc))
        {
            return true;
        }

        var ruleName = name?.Trim() ?? string.Empty;
        if (ruleName.Length > 0)
        {
            foreach (var prefix in ProtectedNamePrefixes)
            {
                if (ruleName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (ruleName.Contains("(DNS", StringComparison.OrdinalIgnoreCase)
                || ruleName.Contains("(DHCP", StringComparison.OrdinalIgnoreCase)
                || ruleName.Contains("(mDNS", StringComparison.OrdinalIgnoreCase)
                || ruleName.Contains("Loopback", StringComparison.OrdinalIgnoreCase)
                || ruleName.Contains("Windows Defender", StringComparison.OrdinalIgnoreCase)
                || ruleName.Contains("Microsoft Defender", StringComparison.OrdinalIgnoreCase)
                || ruleName.Contains("Windows Update", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var app = applicationName?.Trim() ?? string.Empty;
        if (app.Length > 0)
        {
            var fileName = Path.GetFileName(app);
            foreach (var exe in ProtectedExecutableNames)
            {
                if (string.Equals(fileName, exe, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static (FirewallRiskLevel Level, string? Reason) EvaluateRisk(FirewallRuleEntry rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        if (!rule.Enabled || rule.Action != FirewallAction.Allow || rule.Direction != FirewallDirection.Inbound)
        {
            return (FirewallRiskLevel.None, null);
        }

        var isProtected = IsProtectedRule(rule);
        var appliesPublic = rule.Profiles.Contains(FirewallProfileKind.Public);
        var anyRemote = IsAnyValue(rule.RemoteAddresses);
        var widePorts = IsAnyValue(rule.LocalPorts) || IsWidePortRange(rule.LocalPorts);
        var anyProtocol = IsAnyValue(rule.Protocol);

        if (appliesPublic && anyRemote && (widePorts || anyProtocol))
        {
            return (
                FirewallRiskLevel.High,
                "Public profile allows inbound traffic from any remote address across broad ports or protocol.");
        }

        if (appliesPublic && anyRemote)
        {
            return (
                FirewallRiskLevel.Medium,
                "Public profile allows inbound traffic from any remote address.");
        }

        if (!isProtected && anyRemote && (widePorts || anyProtocol))
        {
            return (
                FirewallRiskLevel.Medium,
                "Allows inbound traffic from any remote address across broad ports or protocol.");
        }

        if (appliesPublic)
        {
            return (
                FirewallRiskLevel.Low,
                "Inbound allow rule is enabled on the Public profile.");
        }

        if (!isProtected && anyRemote)
        {
            return (
                FirewallRiskLevel.Low,
                "Inbound allow rule accepts connections from any remote address.");
        }

        return (FirewallRiskLevel.None, null);
    }

    public static FirewallRuleEntry Annotate(FirewallRuleEntry rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var isProtected = IsProtectedRule(rule);
        var (risk, reason) = EvaluateRisk(rule);
        return rule with
        {
            IsProtected = isProtected,
            RiskLevel = risk,
            RiskReason = reason,
        };
    }

    public static IReadOnlyList<FirewallProfileKind> ParseProfileBitmask(int profileMask)
    {
        if (profileMask == 0)
        {
            return [];
        }

        var list = new List<FirewallProfileKind>(3);
        if ((profileMask & ProfileBitDomain) != 0)
        {
            list.Add(FirewallProfileKind.Domain);
        }

        if ((profileMask & ProfileBitPrivate) != 0)
        {
            list.Add(FirewallProfileKind.Private);
        }

        if ((profileMask & ProfileBitPublic) != 0)
        {
            list.Add(FirewallProfileKind.Public);
        }

        return list;
    }

    private static bool IsAnyValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var trimmed = raw.Trim();
        return trimmed == "*"
            || trimmed.Equals("Any", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("0.0.0.0/0", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("::/0", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsWidePortRange(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            if (part == "*" || part.Equals("Any", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var dash = part.IndexOf('-');
            if (dash > 0
                && int.TryParse(part[..dash], out var start)
                && int.TryParse(part[(dash + 1)..], out var end)
                && end >= start
                && (end - start) >= 1000)
            {
                return true;
            }
        }

        return false;
    }
}
