namespace OpenPCManager.Core;

public enum AntivirusState { On, Off, Snoozed, Expired }

public sealed record AntivirusProduct(string Name, AntivirusState State, bool SignaturesUpToDate)
{
    public bool IsDefender => Name.Contains("Defender", StringComparison.OrdinalIgnoreCase);

    // Windows localises Defender's name in the OS language, which need not be the app's.
    public string DisplayName => IsDefender ? "Microsoft Defender" : Name;
}

public enum ProtectionMode { Off, On, Audit }

/// <summary>What Microsoft Defender reports. A null member could not be read.</summary>
public sealed record DefenderFacts
{
    public bool Active { get; init; }
    public bool? RealTime { get; init; }
    public int? SignatureAgeDays { get; init; }
    public bool? TamperProtected { get; init; }
    public ProtectionMode? Pua { get; init; }
    public ProtectionMode? NetworkProtection { get; init; }
    public ProtectionMode? FolderAccess { get; init; }
    public int? MapsReporting { get; init; }
}

public sealed record ThreatRecord(DateTimeOffset Time, string Name);

/// <summary>Raw readings from this PC. Null always means "could not read", never "fine".</summary>
public sealed record SecurityFacts
{
    public IReadOnlyList<AntivirusProduct>? Antivirus { get; init; }
    public bool? AntivirusHealthy { get; init; }
    public bool? FirewallHealthy { get; init; }
    public DefenderFacts? Defender { get; init; }
    public bool? SmartScreen { get; init; }
    public bool? Uac { get; init; }
    public int? DaysSinceUpdate { get; init; }
    public bool? SecureBoot { get; init; }
    public bool? RemoteDesktop { get; init; }
    public IReadOnlyList<ThreatRecord>? Threats { get; init; }
}

public interface ISecurityReader
{
    SecurityFacts Read();
}

/// <summary>Info is shown but never counts as a problem. Unknown and NotApplicable are not "good".</summary>
public enum CheckState { Risk, Attention, Good, Info, Unknown, NotApplicable }

/// <summary><paramref name="Detail"/> names the sentence to show; <paramref name="Argument"/> fills it in.</summary>
public sealed record SecurityCheck(string Id, CheckState State, string Detail, string Argument = "");

public static class SecurityEvaluator
{
    public static readonly IReadOnlyList<string> Ids =
    [
        "antivirus", "signatures", "firewall", "pua", "smartscreen", "uac", "updates", "tamper",
        "secureboot", "remotedesktop", "network", "folders",
    ];

    /// <summary>One check per id, worst first.</summary>
    public static IReadOnlyList<SecurityCheck> Evaluate(SecurityFacts facts)
    {
        var running = facts.Antivirus?.Where(p => p.State == AntivirusState.On).ToList() ?? [];
        var thirdParty = string.Join(", ", running.Where(p => !p.IsDefender).Select(p => p.Name));
        var defender = facts.Defender is { Active: true } active ? active : null;

        SecurityCheck[] checks =
        [
            Antivirus(facts, running, defender),
            Signatures(running, defender),
            Switch("firewall", facts.FirewallHealthy, whenOff: CheckState.Risk),
            ForDefender("pua", defender, thirdParty, d => d.Pua switch
            {
                ProtectionMode.On => new("pua", CheckState.Good, "pua_on"),
                ProtectionMode.Audit => new("pua", CheckState.Attention, "pua_audit"),
                ProtectionMode.Off => new("pua", CheckState.Attention, "pua_off"),
                _ => Unknown("pua"),
            }),
            Switch("smartscreen", facts.SmartScreen, whenOff: CheckState.Risk),
            Switch("uac", facts.Uac, whenOff: CheckState.Risk),
            facts.DaysSinceUpdate is int days
                ? new("updates", days <= 40 ? CheckState.Good : days <= 90 ? CheckState.Attention : CheckState.Risk,
                    days == 0 ? "updates_today" : "updates_days", days.ToString())
                : Unknown("updates"),
            ForDefender("tamper", defender, thirdParty, d => Switch("tamper", d.TamperProtected, whenOff: CheckState.Attention)),
            Switch("secureboot", facts.SecureBoot, whenOff: CheckState.Attention),
            facts.RemoteDesktop is bool remote
                ? new("remotedesktop", remote ? CheckState.Attention : CheckState.Good, remote ? "remotedesktop_on" : "remotedesktop_off")
                : Unknown("remotedesktop"),
            // Off by default and able to block ordinary programs, so they are reported, not scored.
            ForDefender("network", defender, thirdParty, d => Optional("network", d.NetworkProtection)),
            ForDefender("folders", defender, thirdParty, d => Optional("folders", d.FolderAccess)),
        ];

        return checks.OrderBy(c => c.State).ToList();
    }

    private static SecurityCheck Antivirus(SecurityFacts facts, List<AntivirusProduct> running, DefenderFacts? defender)
    {
        if (defender is { RealTime: false })
        {
            return new("antivirus", CheckState.Risk, "antivirus_realtime_off");
        }

        if (running.Count > 0)
        {
            return new("antivirus", CheckState.Good, "antivirus_on", string.Join(", ", running.Select(p => p.DisplayName)));
        }

        // An empty or unreadable product list falls back to the Security Center verdict.
        if (facts.Antivirus is { Count: > 0 } || facts.AntivirusHealthy == false)
        {
            return new("antivirus", CheckState.Risk, "antivirus_off");
        }

        return facts.AntivirusHealthy == true ? new("antivirus", CheckState.Good, "antivirus_healthy") : Unknown("antivirus");
    }

    private static SecurityCheck Signatures(List<AntivirusProduct> running, DefenderFacts? defender)
    {
        if (defender?.SignatureAgeDays is int days)
        {
            var state = days <= 7 ? CheckState.Good : days <= 14 ? CheckState.Attention : CheckState.Risk;
            return new("signatures", state, days == 0 ? "signatures_today" : "signatures_days", days.ToString());
        }

        if (running.Count == 0)
        {
            return Unknown("signatures");
        }

        return running.All(p => p.SignaturesUpToDate)
            ? new("signatures", CheckState.Good, "signatures_current")
            : new("signatures", CheckState.Risk, "signatures_old");
    }

    private static SecurityCheck Switch(string id, bool? on, CheckState whenOff) => on switch
    {
        true => new(id, CheckState.Good, id + "_on"),
        false => new(id, whenOff, id + "_off"),
        null => Unknown(id),
    };

    private static SecurityCheck Optional(string id, ProtectionMode? mode) => mode switch
    {
        ProtectionMode.On => new(id, CheckState.Good, id + "_on"),
        ProtectionMode.Audit or ProtectionMode.Off => new(id, CheckState.Info, id + "_off"),
        _ => Unknown(id),
    };

    // These switches belong to Defender. With another antivirus in charge they do not apply.
    private static SecurityCheck ForDefender(string id, DefenderFacts? defender, string thirdParty, Func<DefenderFacts, SecurityCheck> check)
    {
        if (defender is not null)
        {
            return check(defender);
        }

        return thirdParty.Length > 0 ? new(id, CheckState.NotApplicable, "other_antivirus", thirdParty) : Unknown(id);
    }

    private static SecurityCheck Unknown(string id) => new(id, CheckState.Unknown, "unknown");
}

/// <summary>One reading of resource use. A null CPU value means there is no previous reading yet.</summary>
public sealed record ResourceSample(
    double? CpuPercent, long MemoryUsed, long MemoryTotal, long DiskUsed, long DiskTotal, long DownPerSecond, long UpPerSecond);

public interface ISystemMeter
{
    ResourceSample Sample();
}

public enum DefenderScanType { Quick = 1, Full = 2, CustomPath = 3 }

public enum DefenderScanStatus { Clean, ThreatsFound, Cancelled, Unavailable, InvalidPath, Failed }

public sealed record DefenderScanResult(
    DefenderScanType ScanType,
    DefenderScanStatus Status,
    int ExitCode,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    string? TargetPath = null,
    string? Detail = null);

public interface IDefenderScanner
{
    bool IsAvailable { get; }
    Task<DefenderScanResult> RunAsync(DefenderScanType scanType, string? customPath = null, CancellationToken cancel = default);
}
