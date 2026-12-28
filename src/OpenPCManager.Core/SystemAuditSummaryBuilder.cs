using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Security;

namespace OpenPCManager.Core;

public enum AuditStatusTone
{
    Good,
    Attention,
    Risk,
    Unknown,
}

public sealed record SecurityAuditCounts(
    int Total,
    int Risk,
    int Attention,
    int Good,
    int Info,
    int Unknown,
    int NotApplicable);

public sealed record DefenderExclusionAuditSummary(
    bool Available,
    bool AccessDenied,
    int Total,
    int Critical,
    int High,
    int Medium,
    int Low);

public sealed record FirewallAuditCounts(
    bool Readable,
    bool CountsComplete,
    int TotalRules,
    bool Truncated,
    int EnabledProfiles,
    int DisabledProfiles,
    int HighRiskCount,
    int MediumRiskCount);

public sealed record NetworkPostureFlags(
    bool ProxyEnabled,
    bool HasSuspiciousProxy,
    bool HasAutoConfigUrl,
    bool HostsReadable,
    int SuspiciousHostsCount,
    int ActiveAdapterCount,
    int ListeningCount,
    int EstablishedCount);

public sealed record HardwareHealthSummary(
    HardwareHealthLevel OverallHealth,
    int WarningCount,
    int CriticalCount,
    int DiskCount,
    int HealthyDiskCount,
    int WarningDiskCount,
    int CriticalDiskCount,
    bool BatteryPresent,
    HardwareHealthLevel BatteryHealth,
    int? MaxDiskTempCelsius,
    int? MaxDiskWearPercent,
    bool HasDeepStorageData);

/// <summary>
/// Redacted, read-only system audit summary shared by CLI (<c>pcctl audit</c>) and MCP (<c>get_system_audit</c>).
/// Intentionally excludes raw usernames, hostnames, serial numbers, IP addresses, and full user file paths.
/// </summary>
public sealed record SystemAuditSummary(
    int SchemaVersion,
    DateTimeOffset GeneratedAtUtc,
    AuditStatusTone OverallTone,
    IReadOnlyList<string> ReasonKeys,
    SecurityAuditCounts? Security,
    DefenderExclusionAuditSummary? DefenderExclusions,
    FirewallAuditCounts? Firewall,
    NetworkPostureFlags? Network,
    HardwareHealthSummary? Hardware);

/// <summary>
/// Pure aggregator that summarizes read-only subsystem snapshots without leaking identifying details.
/// </summary>
public static class SystemAuditSummaryBuilder
{
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonIndentedOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly JsonSerializerOptions JsonCompactOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static SystemAuditSummary Build(
        IReadOnlyList<SecurityCheck>? securityChecks = null,
        DefenderExclusionAudit? defenderExclusions = null,
        FirewallAuditSnapshot? firewall = null,
        NetworkLocalSnapshot? network = null,
        HardwareSnapshot? hardware = null,
        DateTimeOffset? generatedAtUtc = null)
    {
        var securitySummary = SummarizeSecurity(securityChecks);
        var defenderSummary = SummarizeDefenderExclusions(defenderExclusions);
        var firewallSummary = SummarizeFirewall(firewall);
        var networkSummary = SummarizeNetwork(network);
        var hardwareSummary = SummarizeHardware(hardware);

        var (tone, reasons) = EvaluateOverall(
            securitySummary,
            defenderSummary,
            firewallSummary,
            networkSummary,
            hardwareSummary);

        return new SystemAuditSummary(
            SchemaVersion: SchemaVersion,
            GeneratedAtUtc: (generatedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            OverallTone: tone,
            ReasonKeys: reasons,
            Security: securitySummary,
            DefenderExclusions: defenderSummary,
            Firewall: firewallSummary,
            Network: networkSummary,
            Hardware: hardwareSummary);
    }

    /// <summary>
    /// Serializes a <see cref="SystemAuditSummary"/> to camelCase JSON while redacting any user paths
    /// or usernames that could ever have been inserted into <see cref="SystemAuditSummary.ReasonKeys"/>.
    /// </summary>
    public static string ToSanitizedJson(
        SystemAuditSummary summary,
        bool indented = true,
        string? userName = null,
        string? userProfilePath = null)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var cleanReasons = summary.ReasonKeys
            .Where(static r => !string.IsNullOrWhiteSpace(r))
            .Select(r => ConfigTransferService.RedactText(r, userProfilePath, userName))
            .ToList();

        var sanitized = summary with { ReasonKeys = cleanReasons };
        return JsonSerializer.Serialize(sanitized, indented ? JsonIndentedOptions : JsonCompactOptions);
    }

    private static SecurityAuditCounts? SummarizeSecurity(IReadOnlyList<SecurityCheck>? checks)
    {
        if (checks is null)
        {
            return null;
        }

        int risk = 0, attention = 0, good = 0, info = 0, unknown = 0, notApplicable = 0;
        foreach (var check in checks)
        {
            if (check is null)
            {
                continue;
            }

            switch (check.State)
            {
                case CheckState.Risk:
                    risk++;
                    break;
                case CheckState.Attention:
                    attention++;
                    break;
                case CheckState.Good:
                    good++;
                    break;
                case CheckState.Info:
                    info++;
                    break;
                case CheckState.NotApplicable:
                    notApplicable++;
                    break;
                default:
                    unknown++;
                    break;
            }
        }

        var total = risk + attention + good + info + unknown + notApplicable;
        return new SecurityAuditCounts(total, risk, attention, good, info, unknown, notApplicable);
    }

    private static DefenderExclusionAuditSummary? SummarizeDefenderExclusions(DefenderExclusionAudit? audit)
    {
        if (audit is null)
        {
            return null;
        }

        return new DefenderExclusionAuditSummary(
            Available: audit.IsAvailable,
            AccessDenied: audit.AccessDenied,
            Total: audit.TotalCount,
            Critical: audit.CriticalCount,
            High: audit.HighCount,
            Medium: audit.MediumCount,
            Low: audit.LowCount);
    }

    private static FirewallAuditCounts? SummarizeFirewall(FirewallAuditSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return null;
        }

        var enabledProfiles = 0;
        var disabledProfiles = 0;
        foreach (var profile in snapshot.Profiles)
        {
            if (profile.Enabled)
            {
                enabledProfiles++;
            }
            else
            {
                disabledProfiles++;
            }
        }

        if (!snapshot.Readable)
        {
            return new FirewallAuditCounts(
                Readable: false,
                CountsComplete: false,
                TotalRules: snapshot.TotalRuleCount,
                Truncated: snapshot.Truncated,
                EnabledProfiles: enabledProfiles,
                DisabledProfiles: disabledProfiles,
                HighRiskCount: 0,
                MediumRiskCount: 0);
        }

        int highRisk;
        int mediumRisk;
        bool countsComplete;

        if (snapshot.TotalHighRiskCount >= 0 && snapshot.TotalMediumRiskCount >= 0)
        {
            highRisk = snapshot.TotalHighRiskCount;
            mediumRisk = snapshot.TotalMediumRiskCount;
            countsComplete = true;
        }
        else
        {
            highRisk = snapshot.Rules.Count(static r => r.RiskLevel == FirewallRiskLevel.High);
            mediumRisk = snapshot.Rules.Count(static r => r.RiskLevel == FirewallRiskLevel.Medium);
            countsComplete = !snapshot.Truncated;
        }

        return new FirewallAuditCounts(
            Readable: true,
            CountsComplete: countsComplete,
            TotalRules: snapshot.TotalRuleCount,
            Truncated: snapshot.Truncated,
            EnabledProfiles: enabledProfiles,
            DisabledProfiles: disabledProfiles,
            HighRiskCount: highRisk,
            MediumRiskCount: mediumRisk);
    }

    private static NetworkPostureFlags? SummarizeNetwork(NetworkLocalSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return null;
        }

        var activeAdapters = 0;
        foreach (var adapter in snapshot.Adapters)
        {
            if (adapter.IsUp && !NetworkPolicy.IsVirtualOrInactiveNoise(adapter))
            {
                activeAdapters++;
            }
        }

        return new NetworkPostureFlags(
            ProxyEnabled: snapshot.Proxy.ProxyEnabled,
            HasSuspiciousProxy: snapshot.Proxy.HasSuspiciousProxy,
            HasAutoConfigUrl: !string.IsNullOrWhiteSpace(snapshot.Proxy.AutoConfigUrl),
            HostsReadable: snapshot.Hosts.Readable,
            SuspiciousHostsCount: snapshot.Hosts.SuspiciousCount,
            ActiveAdapterCount: activeAdapters,
            ListeningCount: Math.Max(0, snapshot.ListeningCount),
            EstablishedCount: Math.Max(0, snapshot.EstablishedCount));
    }

    private static HardwareHealthSummary? SummarizeHardware(HardwareSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return null;
        }

        var (overall, warnings, criticals) = HardwarePolicy.ComputeOverallHealth(snapshot);
        var healthyDisks = 0;
        var warningDisks = 0;
        var criticalDisks = 0;
        int? maxTemp = null;
        int? maxWear = null;

        foreach (var disk in snapshot.Disks)
        {
            switch (disk.Health)
            {
                case HardwareHealthLevel.Healthy:
                    healthyDisks++;
                    break;
                case HardwareHealthLevel.Warning:
                    warningDisks++;
                    break;
                case HardwareHealthLevel.Critical:
                    criticalDisks++;
                    break;
            }

            if (HardwarePolicy.NormalizeTemperature(disk.Reliability?.TemperatureCelsius) is { } temp)
            {
                maxTemp = maxTemp is null ? temp : Math.Max(maxTemp.Value, temp);
            }

            if (HardwarePolicy.NormalizeWearPercent(disk.Reliability?.WearPercent) is { } wear)
            {
                maxWear = maxWear is null ? wear : Math.Max(maxWear.Value, wear);
            }
        }

        var batteryHealth = snapshot.Battery.Present
            ? HardwarePolicy.ClassifyBatteryHealth(snapshot.Battery)
            : HardwareHealthLevel.Unknown;

        return new HardwareHealthSummary(
            OverallHealth: overall,
            WarningCount: warnings,
            CriticalCount: criticals,
            DiskCount: snapshot.Disks.Count,
            HealthyDiskCount: healthyDisks,
            WarningDiskCount: warningDisks,
            CriticalDiskCount: criticalDisks,
            BatteryPresent: snapshot.Battery.Present,
            BatteryHealth: batteryHealth,
            MaxDiskTempCelsius: maxTemp,
            MaxDiskWearPercent: maxWear,
            HasDeepStorageData: snapshot.HasDeepStorageData);
    }

    private static (AuditStatusTone Tone, IReadOnlyList<string> Reasons) EvaluateOverall(
        SecurityAuditCounts? security,
        DefenderExclusionAuditSummary? defender,
        FirewallAuditCounts? firewall,
        NetworkPostureFlags? network,
        HardwareHealthSummary? hardware)
    {
        var riskReasons = new List<string>();
        var attentionReasons = new List<string>();
        var unknownReasons = new List<string>();
        var hasKnownSignal = false;

        if (security is not null)
        {
            if (security.Risk > 0)
            {
                riskReasons.Add("security.checks_at_risk");
            }

            if (security.Attention > 0)
            {
                attentionReasons.Add("security.checks_need_attention");
            }

            if (security.Good + security.Risk + security.Attention > 0)
            {
                hasKnownSignal = true;
            }

            if (security.Unknown > 0 || security.Total == 0)
            {
                unknownReasons.Add("security.unknown");
            }
        }

        if (defender is not null)
        {
            if (!defender.Available || defender.AccessDenied)
            {
                attentionReasons.Add("defender.unavailable");
            }
            else
            {
                hasKnownSignal = true;
                if (defender.Critical > 0)
                {
                    riskReasons.Add("defender.critical_exclusions");
                }
                else if (defender.High > 0 || defender.Medium > 0)
                {
                    attentionReasons.Add("defender.broad_exclusions");
                }
            }
        }

        if (firewall is not null)
        {
            if (!firewall.Readable)
            {
                attentionReasons.Add("firewall.unreadable");
            }
            else
            {
                hasKnownSignal = true;
                if (firewall.DisabledProfiles > 0)
                {
                    riskReasons.Add("firewall.profile_disabled");
                }

                if (firewall.HighRiskCount > 0)
                {
                    riskReasons.Add("firewall.high_risk_rules");
                }

                if (firewall.MediumRiskCount > 0)
                {
                    attentionReasons.Add("firewall.medium_risk_rules");
                }

                if (!firewall.CountsComplete)
                {
                    attentionReasons.Add("firewall.counts_incomplete");
                }
            }
        }

        if (network is not null)
        {
            hasKnownSignal = true;
            if (network.HasSuspiciousProxy)
            {
                riskReasons.Add("network.suspicious_proxy");
            }

            if (network.SuspiciousHostsCount > 0)
            {
                riskReasons.Add("network.suspicious_hosts");
            }

            if (network.HasAutoConfigUrl)
            {
                attentionReasons.Add("network.proxy_autoconfig");
            }

            if (!network.HostsReadable)
            {
                attentionReasons.Add("network.hosts_unreadable");
            }
        }

        if (hardware is not null)
        {
            if (hardware.OverallHealth == HardwareHealthLevel.Critical)
            {
                hasKnownSignal = true;
                riskReasons.Add("hardware.critical");
            }
            else if (hardware.OverallHealth == HardwareHealthLevel.Warning)
            {
                hasKnownSignal = true;
                attentionReasons.Add("hardware.warning");
            }
            else if (hardware.OverallHealth == HardwareHealthLevel.Healthy)
            {
                hasKnownSignal = true;
            }
            else
            {
                unknownReasons.Add("hardware.unknown");
            }
        }

        if (riskReasons.Count > 0)
        {
            return (AuditStatusTone.Risk, [.. riskReasons, .. attentionReasons, .. unknownReasons]);
        }

        if (attentionReasons.Count > 0)
        {
            return (AuditStatusTone.Attention, [.. attentionReasons, .. unknownReasons]);
        }

        if (!hasKnownSignal)
        {
            return (AuditStatusTone.Unknown, unknownReasons);
        }

        if (unknownReasons.Count > 0)
        {
            return (AuditStatusTone.Attention, unknownReasons);
        }

        return (AuditStatusTone.Good, []);
    }
}
