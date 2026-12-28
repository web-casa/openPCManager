using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPCManager.Core;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Cli;

public sealed record PcctlResult(bool Ok, int ExitCode, string? JsonPayload, string? ErrorMessage);

/// <summary>
/// Strictly read-only query and proposal engine shared by <c>pcctl</c> CLI commands and the
/// stdio MCP server. Holds no mutation, deletion, recycling, elevation, or approval capability.
/// </summary>
public sealed class ReadOnlyPcctlService(
    Scanner scanner,
    SnapshotStore store,
    IReadOnlyList<ScanRule> rules,
    string userId,
    string userName,
    ISecurityReader? securityReader = null,
    ISystemMeter? systemMeter = null,
    IStartupReader? startupReader = null,
    IInstalledAppReader? installedAppReader = null,
    TimeProvider? clock = null,
    string? rulesVersion = null,
    INetworkDiagnosticsReader? networkReader = null,
    IHardwareReader? hardwareReader = null,
    IDefenderAdvancedReader? defenderAdvancedReader = null,
    IFirewallReadOnlyReader? firewallReader = null,
    IDefenderEventLogReader? defenderEventLogReader = null,
    IPersistenceAuditor? persistenceAuditor = null,
    IPowerDiagReader? powerDiagReader = null)
{
    public const int SchemaVersion = 1;
    public const int Ok = 0, Partial = 1, BadArguments = 2, Failed = 3;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly string _rulesVersion = string.IsNullOrWhiteSpace(rulesVersion) ? ScanRules.Version : rulesVersion;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public PcctlResult RunCleanScan(CancellationToken cancel = default) => Guard(() =>
    {
        var snapshot = scanner.Scan(rules, userId, _rulesVersion, cancel);
        store.Save(snapshot);
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "scan",
            snapshot.ScanId,
            snapshot.StartedAt,
            snapshot.Status,
            snapshot.RulesVersion,
            snapshot.Bytes,
            snapshot.ReclaimableBytes,
            Candidates = snapshot.Candidates.Select(c => Summary(snapshot.ScanId, c)),
            Skipped = snapshot.Skipped.GroupBy(s => s.Reason).OrderBy(g => g.Key).Select(g => new { Reason = g.Key, Count = g.Count() }),
        });
        var exitCode = snapshot.Status == ScanStatus.Complete ? Ok : Partial;
        return new PcctlResult(true, exitCode, payload, null);
    });

    public PcctlResult ListRecentScans(int limit = 10) => Guard(() =>
    {
        if (limit is < 1 or > 50)
        {
            return Bad("limit must be between 1 and 50.");
        }

        var scans = store.ListFor(userId, rules, limit);
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "recent_scans",
            Scans = scans.Select(s => new
            {
                s.ScanId,
                s.StartedAt,
                s.Status,
                s.RulesVersion,
                s.Bytes,
                s.ReclaimableBytes,
                CandidateCount = s.Candidates.Count,
            }),
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult InspectCleanCandidate(string scanId, string candidateId, bool includePaths = false, int limit = 50) => Guard(() =>
    {
        if (limit is < 0 or > 500)
        {
            return Bad("limit must be between 0 and 500.");
        }

        if (Find(scanId) is not { } snapshot)
        {
            return Bad("No such scan. Run 'pcctl scan' again.");
        }

        var candidate = snapshot.Candidates.FirstOrDefault(c => ScanCandidate.PublicId(snapshot.ScanId, c.Rule.Id) == candidateId);
        if (candidate is null)
        {
            return Bad("No such candidate in this scan.");
        }

        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "candidate",
            snapshot.ScanId,
            snapshot.Status,
            Candidate = Summary(snapshot.ScanId, candidate),
            Files = candidate.Files.OrderByDescending(f => f.Facts.Bytes).Take(limit).Select(f => new
            {
                Path = includePaths ? Shown(candidate, f.Path) : null,
                f.Facts.Bytes,
                f.Facts.ModifiedUtc,
                f.FreesSpace,
            }),
        });
        var exitCode = snapshot.Status == ScanStatus.Complete ? Ok : Partial;
        return new PcctlResult(true, exitCode, payload, null);
    });

    public PcctlResult ProposeCleanPlan(
        string scanId,
        decimal? freeGb = null,
        IReadOnlyList<string>? includeCandidateIds = null,
        bool offline = false) => Guard(() =>
    {
        if (freeGb is { } g && (g <= 0 || g > 1_000_000))
        {
            return Bad("--free-gb must be a number above zero.");
        }

        if (Find(scanId) is not { } snapshot)
        {
            return Bad("No such scan. Run 'pcctl scan' again.");
        }

        var all = snapshot.Candidates.ToDictionary(c => ScanCandidate.PublicId(snapshot.ScanId, c.Rule.Id));
        var included = (includeCandidateIds ?? [])
            .Select(id => id.Trim())
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        foreach (var id in included)
        {
            if (!all.TryGetValue(id, out var wanted) || wanted.Rule.Risk == Risk.Protected || (offline && wanted.Rule.NeedsNetwork))
            {
                return Bad($"'{id}' cannot be included.");
            }
        }

        // Only low-risk items are proposed by themselves; anything else has to be named.
        var chosen = all.Where(p => p.Value.Rule.Risk == Risk.Low && !(offline && p.Value.Rule.NeedsNetwork) || included.Contains(p.Key)).ToList();
        // Over the chosen set as a whole: a file linked into a candidate that is left out stays.
        var bytes = ScanCandidate.Reclaimable(chosen.Select(p => p.Value));
        long? goalBytes = freeGb is { } goal ? (long)(goal * 1024 * 1024 * 1024) : null;
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "plan",
            snapshot.ScanId,
            snapshot.RulesVersion,
            CandidateIds = chosen.Select(p => p.Key),
            ExpectedBytes = bytes,
            GoalBytes = goalBytes,
            ShortfallBytes = goalBytes is { } wantedBytes ? Math.Max(0, wantedBytes - bytes) : (long?)null,
            CouldAlsoInclude = all.Where(p => p.Value.Rule.Risk == Risk.Review && !included.Contains(p.Key) && !(offline && p.Value.Rule.NeedsNetwork))
                .Select(p => Summary(snapshot.ScanId, p.Value)),
            Approval = "pcctl cannot approve or clean. Save this output to a file to open it in openPCManager, which checks it again on this PC. This version of the app only previews.",
        });
        var exitCode = snapshot.Status == ScanStatus.Complete ? Ok : Partial;
        return new PcctlResult(true, exitCode, payload, null);
    });

    public PcctlResult ListCleanRules() => Guard(() =>
    {
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "clean_rules",
            RulesVersion = _rulesVersion,
            rules.Count,
            Rules = rules.Select(r => new
            {
                RuleId = r.Id,
                r.Risk,
                r.NeedsNetwork,
                r.Action,
                r.MinAgeDays,
                Locations = r.Targets.Select(t => t.Root).Distinct().ToList(),
            }),
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult GetSystemHealth() => Guard(() =>
    {
        if (securityReader is null || systemMeter is null)
        {
            return new PcctlResult(false, Failed, null, "System health readers are unavailable in this environment.");
        }

        var facts = securityReader.Read();
        var checks = SecurityEvaluator.Evaluate(facts);
        var sample = systemMeter.Sample();
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "system_health",
            CheckedAt = _clock.GetUtcNow(),
            SecurityChecks = checks.Select(c => new
            {
                c.Id,
                c.State,
                c.Detail,
                Argument = RedactText(c.Argument),
            }),
            RecentThreatCount = facts.Threats?.Count ?? 0,
            Resources = new
            {
                sample.CpuPercent,
                MemoryUsedBytes = sample.MemoryUsed,
                MemoryTotalBytes = sample.MemoryTotal,
                DiskUsedBytes = sample.DiskUsed,
                DiskTotalBytes = sample.DiskTotal,
                NetworkDownBytesPerSec = sample.DownPerSecond,
                NetworkUpBytesPerSec = sample.UpPerSecond,
            },
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult ListStartupItems(string? scope = null, int limit = 100) => Guard(() =>
    {
        if (startupReader is null)
        {
            return new PcctlResult(false, Failed, null, "Startup reader is unavailable in this environment.");
        }

        if (limit is < 1 or > 500)
        {
            return Bad("limit must be between 1 and 500.");
        }

        StartupScope? scopeFilter;
        var normalizedScope = (scope ?? "").Trim();
        if (normalizedScope.Length == 0 || normalizedScope.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            scopeFilter = null;
        }
        else if (normalizedScope.Equals("currentUser", StringComparison.OrdinalIgnoreCase))
        {
            scopeFilter = StartupScope.CurrentUser;
        }
        else if (normalizedScope.Equals("machine", StringComparison.OrdinalIgnoreCase))
        {
            scopeFilter = StartupScope.Machine;
        }
        else
        {
            return Bad("scope must be 'all', 'currentUser', or 'machine'.");
        }

        var entries = startupReader.ListAll();
        var filtered = scopeFilter is { } s
            ? entries.Where(e => e.Scope == s).ToList()
            : entries;
        var shown = filtered
            .OrderBy(e => e.Scope)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(e => new
            {
                e.Id,
                Name = RedactText(e.Name),
                e.Source,
                e.Scope,
                e.State,
                e.IsProtected,
                e.RequiresElevation,
            })
            .ToList();

        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "startup_items",
            TotalCount = filtered.Count,
            ShownCount = shown.Count,
            Items = shown,
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult ListInstalledApps(string? query = null, int limit = 100) => Guard(() =>
    {
        if (installedAppReader is null)
        {
            return new PcctlResult(false, Failed, null, "Installed apps reader is unavailable in this environment.");
        }

        if (limit is < 1 or > 500)
        {
            return Bad("limit must be between 1 and 500.");
        }

        var all = installedAppReader.ListAll();
        var trimmed = (query ?? "").Trim();
        IEnumerable<InstalledSoftware> filtered = all;
        if (trimmed.Length > 0)
        {
            filtered = filtered.Where(a =>
                a.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || a.Publisher.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        var filteredList = filtered.ToList();
        var shown = filteredList
            .OrderByDescending(a => a.EstimatedBytes)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(a => new
            {
                a.Id,
                Name = RedactText(a.Name),
                Publisher = RedactText(a.Publisher),
                a.Version,
                a.Kind,
                a.Scope,
                a.EstimatedBytes,
                a.InstalledOn,
                a.IsProtected,
            })
            .ToList();

        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "installed_apps",
            TotalCount = filteredList.Count,
            ShownCount = shown.Count,
            Apps = shown,
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult GetNetworkStatus() => Guard(() =>
    {
        if (networkReader is null)
        {
            return new PcctlResult(false, Failed, null, "Network diagnostics reader is unavailable in this environment.");
        }

        // Strictly offline local snapshot: never invokes RunConnectivityProbeAsync.
        var snap = networkReader.ReadLocalSnapshot();
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "network_status",
            snap.CapturedAt,
            Adapters = snap.Adapters
                .Where(a => !NetworkPolicy.IsVirtualOrInactiveNoise(a))
                .Select(a => new
                {
                    Name = RedactText(a.Name),
                    Description = RedactText(a.Description),
                    a.InterfaceType,
                    a.IsUp,
                    a.SpeedBitsPerSecond,
                    a.IPv4Addresses,
                    a.Gateways,
                    a.DnsServers,
                }),
            Proxy = new
            {
                Enabled = snap.Proxy.ProxyEnabled,
                HasAutoConfig = !string.IsNullOrWhiteSpace(snap.Proxy.AutoConfigUrl),
                snap.Proxy.HasSuspiciousProxy,
                EnvVarCount = snap.Proxy.EnvProxyVariables.Count,
            },
            Hosts = new
            {
                snap.Hosts.Readable,
                snap.Hosts.TotalActiveEntries,
                snap.Hosts.SuspiciousCount,
            },
            snap.EstablishedCount,
            snap.ListeningCount,
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult GetHardwareHealth() => Guard(() =>
    {
        if (hardwareReader is null)
        {
            return new PcctlResult(false, Failed, null, "Hardware reader is unavailable in this environment.");
        }

        // Strictly driverless standard-user snapshot: never triggers elevation or kernel drivers.
        var snap = hardwareReader.ReadBasicSnapshot();
        var (overall, warningCount, criticalCount) = HardwarePolicy.ComputeOverallHealth(snap);
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "hardware_health",
            snap.CapturedAt,
            OverallHealth = overall,
            WarningCount = warningCount,
            CriticalCount = criticalCount,
            Cpu = new
            {
                Name = RedactText(snap.Cpu.Name),
                Manufacturer = RedactText(snap.Cpu.Manufacturer),
                snap.Cpu.PhysicalCores,
                snap.Cpu.LogicalProcessors,
                snap.Cpu.MaxClockMHz,
                snap.Cpu.CurrentClockMHz,
                snap.Cpu.Architecture,
            },
            Memory = new
            {
                snap.Memory.TotalBytes,
                snap.Memory.UsedBytes,
                snap.Memory.AvailableBytes,
                ModuleCount = snap.Memory.Modules.Count,
            },
            Gpus = snap.Gpus.Select(g => new
            {
                Name = RedactText(g.Name),
                Manufacturer = RedactText(g.Manufacturer),
                g.DedicatedVideoMemoryBytes,
                g.DriverVersion,
                g.Status,
            }),
            Motherboard = new
            {
                Manufacturer = RedactText(snap.Motherboard.Manufacturer),
                Product = RedactText(snap.Motherboard.Product),
                BiosVendor = RedactText(snap.Motherboard.BiosVendor),
                snap.Motherboard.BiosVersion,
                snap.Motherboard.BiosReleaseDate,
            },
            Disks = snap.Disks.Select(d => new
            {
                d.DeviceId,
                FriendlyName = RedactText(d.FriendlyName),
                d.MediaType,
                d.BusType,
                d.SizeBytes,
                d.Health,
                d.OperationalStatus,
            }),
            Battery = new
            {
                snap.Battery.Present,
                Chemistry = RedactText(snap.Battery.Chemistry),
                snap.Battery.ChargePercent,
                snap.Battery.PowerStatus,
                snap.Battery.HealthPercent,
                snap.Battery.CycleCount,
                snap.Battery.VoltageMv,
            },
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult GetDefenderExclusions(CancellationToken cancel = default) => Guard(() =>
    {
        if (defenderAdvancedReader is null)
        {
            return new PcctlResult(false, Failed, null, "Defender advanced reader is unavailable in this environment.");
        }

        var audit = defenderAdvancedReader.ReadExclusionsAsync(cancel).GetAwaiter().GetResult();
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "defender_exclusions",
            audit.ReadAtUtc,
            audit.IsAvailable,
            audit.AccessDenied,
            UnavailableReason = RedactText(audit.UnavailableReason),
            audit.CriticalCount,
            audit.HighCount,
            audit.MediumCount,
            audit.LowCount,
            audit.TotalCount,
            Entries = audit.Entries.Select(e => new
            {
                e.Kind,
                // Redact paths, process paths, and IP addresses by default; only non-PII extensions are emitted.
                Value = e.Kind == DefenderExclusionKind.Extension ? RedactText(e.Value) : null,
                e.Risk,
                e.ReasonKeys,
            }),
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult GetFirewallSummary(int limit = 50, CancellationToken cancel = default) => Guard(() =>
    {
        if (firewallReader is null)
        {
            return new PcctlResult(false, Failed, null, "Firewall reader is unavailable in this environment.");
        }

        if (limit is < 1 or > 200)
        {
            return Bad("limit must be between 1 and 200.");
        }

        var snap = firewallReader.AuditAsync(limit, cancel).GetAwaiter().GetResult();
        var highRisk = snap.Rules.Where(r => r.RiskLevel is FirewallRiskLevel.High or FirewallRiskLevel.Medium).ToList();
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "firewall_summary",
            snap.CapturedAtUtc,
            snap.Readable,
            snap.HasElevatedAccess,
            Error = RedactText(snap.Error),
            snap.TotalRuleCount,
            snap.Truncated,
            CountsComplete = !snap.Truncated,
            HighRiskCount = snap.TotalHighRiskCount >= 0 ? snap.TotalHighRiskCount : highRisk.Count(r => r.RiskLevel == FirewallRiskLevel.High),
            MediumRiskCount = snap.TotalMediumRiskCount >= 0 ? snap.TotalMediumRiskCount : highRisk.Count(r => r.RiskLevel == FirewallRiskLevel.Medium),
            Profiles = snap.Profiles.Select(p => new
            {
                p.Profile,
                p.Enabled,
                p.BlockAllInboundTraffic,
                p.NotificationsDisabled,
            }),
            HighRiskRules = highRisk
                .Take(limit)
                .Select(r => new
                {
                    Name = RedactText(r.Name),
                    r.Direction,
                    r.Action,
                    r.Enabled,
                    r.Profiles,
                    r.Protocol,
                    r.LocalPorts,
                    r.RiskLevel,
                    r.IsProtected,
                    RiskReason = RedactText(r.RiskReason),
                }),
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult GetDefenderEvents(int limit = 50, CancellationToken cancel = default) => Guard(() =>
    {
        if (defenderEventLogReader is null)
        {
            return new PcctlResult(false, Failed, null, "Defender event log reader is unavailable in this environment.");
        }

        if (limit is < 1 or > 500)
        {
            return Bad("limit must be between 1 and 500.");
        }

        var snap = defenderEventLogReader.ReadRecentAsync(limit, cancel).GetAwaiter().GetResult();
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "defender_events",
            snap.ReadAtUtc,
            snap.IsAvailable,
            snap.AccessDenied,
            snap.Truncated,
            snap.TotalCount,
            snap.AsrBlockCount,
            snap.AsrAuditCount,
            snap.CfaBlockCount,
            snap.CfaAuditCount,
            snap.ConfigChangeCount,
            Events = snap.Events.Select(e => new
            {
                e.EventId,
                e.Kind,
                e.TimeCreatedUtc,
                e.Level,
                e.RuleId,
                Message = RedactText(e.Message),
            }),
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult GetPersistenceAudit(CancellationToken cancel = default) => Guard(() =>
    {
        if (persistenceAuditor is null)
        {
            return new PcctlResult(false, Failed, null, "Persistence auditor is unavailable in this environment.");
        }

        var snap = persistenceAuditor.AuditAsync(200, cancel).GetAwaiter().GetResult();
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "persistence_audit",
            snap.ReadAtUtc,
            snap.IfeoReadable,
            IfeoCount = snap.IfeoEntries.Count,
            snap.RootCertificatesReadable,
            NonMicrosoftRootCertCount = snap.RootCertificates.Count(c => !c.IsMicrosoftIssued),
            snap.BrowserExtensionsReadable,
            snap.ExtensionsTruncated,
            BrowserExtensionCount = snap.BrowserExtensions.Count,
            Extensions = snap.BrowserExtensions.Take(100).Select(e => new
            {
                e.Browser,
                e.ExtensionId,
                e.Version,
                Name = RedactText(e.Name),
                e.IsManifestV2,
                PermissionCount = e.Permissions.Count,
            }),
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult GetPowerDiagnostics(CancellationToken cancel = default) => Guard(() =>
    {
        if (powerDiagReader is null)
        {
            return new PcctlResult(false, Failed, null, "Power diagnostics reader is unavailable in this environment.");
        }

        var snap = powerDiagReader.ReadAsync(cancel).GetAwaiter().GetResult();
        var payload = Serialize(new
        {
            SchemaVersion,
            Kind = "power_diagnostics",
            snap.ReadAtUtc,
            snap.ActiveSchemeReadable,
            ActiveScheme = snap.ActiveScheme is null ? null : new
            {
                snap.ActiveScheme.SchemeGuid,
                FriendlyName = RedactText(snap.ActiveScheme.FriendlyName),
            },
            snap.LastWakeReadable,
            LastWakeLines = snap.LastWakeLines.Select(RedactText),
            snap.SleepStatesReadable,
            SleepStates = snap.SleepStates.Select(s => new { s.Name, s.Available, s.UnavailableReason }),
        });
        return new PcctlResult(true, Ok, payload, null);
    });

    public PcctlResult GetSystemAudit(CancellationToken cancel = default) => Guard(() =>
    {
        IReadOnlyList<SecurityCheck>? checks = null;
        if (securityReader is not null)
        {
            checks = SecurityEvaluator.Evaluate(securityReader.Read());
        }

        DefenderExclusionAudit? excl = null;
        if (defenderAdvancedReader is not null)
        {
            excl = defenderAdvancedReader.ReadExclusionsAsync(cancel).GetAwaiter().GetResult();
        }

        FirewallAuditSnapshot? fw = null;
        if (firewallReader is not null)
        {
            fw = firewallReader.AuditAsync(50, cancel).GetAwaiter().GetResult();
        }

        NetworkLocalSnapshot? net = networkReader?.ReadLocalSnapshot();
        HardwareSnapshot? hw = hardwareReader?.ReadBasicSnapshot();
        var summary = SystemAuditSummaryBuilder.Build(checks, excl, fw, net, hw, _clock.GetUtcNow());
        var payload = SystemAuditSummaryBuilder.ToSanitizedJson(summary, indented: true, userName: userName);
        return new PcctlResult(true, Ok, payload, null);
    });

    private static readonly System.Text.RegularExpressions.Regex UserProfilePathRegex = new(
        @"(?i)([A-Z]:\\Users\\)[^\\/\r\n""]+",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    public string RedactText(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        var redacted = UserProfilePathRegex.Replace(value, "$1<user>");
        return userName.Length == 0
            ? redacted
            : redacted.Replace(userName, "<user>", StringComparison.OrdinalIgnoreCase);
    }

    private static object Summary(Guid scanId, ScanCandidate c) => new
    {
        Id = ScanCandidate.PublicId(scanId, c.Rule.Id),
        RuleId = c.Rule.Id,
        c.Rule.Risk,
        c.Rule.NeedsNetwork,
        Location = c.Rule.Root,
        Locations = c.Rule.Targets.Select(t => t.Root).Distinct(),
        Files = c.Files.Count,
        c.Bytes,
        c.ReclaimableBytes,
    };

    // The rule's own token stands in for the user's folder, and the user name is blanked below it.
    // The token is left alone: a user called "App" must not turn %LocalAppData% into nonsense.
    private string Shown(ScanCandidate candidate, string path)
    {
        var known = candidate.BaseOf(path)!;
        var shown = known.Token + path[known.Path.Length..];
        // Folder names the rule spells out are ours, not the user's; wildcards and all below are not.
        var written = candidate.Rule.Targets
            .Select(t => string.Join('\\', t.Root.Split('\\').TakeWhile(p => p.IndexOfAny(['*', '?']) < 0)))
            .Where(prefix => shown.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
            .Select(prefix => prefix.Length)
            .Append(known.Token.Length)
            .Max();
        return userName.Length == 0
            ? shown
            : shown[..written] + shown[written..].Replace(userName, "<user>", StringComparison.OrdinalIgnoreCase);
    }

    private ScanSnapshot? Find(string? scanIdText) =>
        Guid.TryParse(scanIdText, out var id) ? store.LoadFor(id, userId, rules) : null;

    private static PcctlResult Guard(Func<PcctlResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is IOException
            or UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException
            or System.ComponentModel.Win32Exception
            or InvalidOperationException
            or PlatformNotSupportedException
            or System.Security.SecurityException)
        {
            // File/system error messages can include full paths or identifiers, so only the exception type name is returned.
            return new PcctlResult(false, Failed, null, $"Failed: {e.GetType().Name}");
        }
    }

    private static PcctlResult Bad(string message) => new(false, BadArguments, null, message);

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
}
