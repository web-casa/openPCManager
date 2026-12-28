using System.Globalization;
using OpenPCManager.Core;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Network;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Cli;

/// <summary>
/// The commands of pcctl. Standard output is JSON only; anything else goes to standard error.
/// User names and full paths are left out unless asked for.
/// </summary>
public sealed class CliRunner(
    Scanner scanner, SnapshotStore store, IReadOnlyList<ScanRule> rules, string userId, string userName,
    TextWriter output, TextWriter error, string? rulesVersion = null,
    ISecurityReader? securityReader = null,
    ISystemMeter? systemMeter = null,
    IStartupReader? startupReader = null,
    IInstalledAppReader? installedAppReader = null,
    INetworkDiagnosticsReader? networkReader = null,
    IHardwareReader? hardwareReader = null,
    IDefenderAdvancedReader? defenderAdvancedReader = null,
    IFirewallReadOnlyReader? firewallReader = null,
    IDefenderEventLogReader? defenderEventLogReader = null,
    IPersistenceAuditor? persistenceAuditor = null,
    IPowerDiagReader? powerDiagReader = null)
{
    public const int SchemaVersion = ReadOnlyPcctlService.SchemaVersion;
    public const int Ok = ReadOnlyPcctlService.Ok, Partial = ReadOnlyPcctlService.Partial,
        BadArguments = ReadOnlyPcctlService.BadArguments, Failed = ReadOnlyPcctlService.Failed;

    private readonly ReadOnlyPcctlService _service = new(
        scanner, store, rules, userId, userName,
        securityReader, systemMeter, startupReader, installedAppReader,
        TimeProvider.System, rulesVersion, networkReader, hardwareReader,
        defenderAdvancedReader, firewallReader, defenderEventLogReader,
        persistenceAuditor, powerDiagReader);

    private const string Usage = """
        pcctl scan
        pcctl clean inspect --scan-id <id> --candidate-id <id> [--paths] [--limit <n>]
        pcctl plan --scan-id <id> [--free-gb <n>] [--include <candidate-id>,...] [--offline]
        pcctl health
        pcctl network
        pcctl hardware
        pcctl audit
        pcctl mcp

        pcctl reads and proposes. Cleaning is approved in the openPCManager window only.
        """;

    public int Run(string[] args, CancellationToken cancel = default) =>
        args switch
        {
            ["scan", .. var rest] when Options(rest, []) is { } => Emit(_service.RunCleanScan(cancel)),
            ["clean", "inspect", .. var rest] when Options(rest, ["scan-id", "candidate-id", "limit"], "paths") is { } o => Inspect(o),
            ["plan", .. var rest] when Options(rest, ["scan-id", "free-gb", "include"], "offline") is { } o => Plan(o),
            ["health"] => Emit(_service.GetSystemHealth()),
            ["network"] => Emit(_service.GetNetworkStatus()),
            ["hardware"] => Emit(_service.GetHardwareHealth()),
            ["audit"] => Emit(_service.GetSystemAudit(cancel)),
            ["mcp", ..] => Bad("pcctl mcp takes no arguments (stdio transport only)."),
            _ => Bad(Usage),
        };

    private int Inspect(Dictionary<string, string> options)
    {
        var limit = 50;
        if (options.TryGetValue("limit", out var text) && (!int.TryParse(text, CultureInfo.InvariantCulture, out limit) || limit < 0))
        {
            return Bad("--limit must be a whole number.");
        }

        return Emit(_service.InspectCleanCandidate(
            options.GetValueOrDefault("scan-id") ?? "",
            options.GetValueOrDefault("candidate-id") ?? "",
            includePaths: options.ContainsKey("paths"),
            limit));
    }

    private int Plan(Dictionary<string, string> options)
    {
        decimal? goal = null;
        if (options.TryGetValue("free-gb", out var text))
        {
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var gb) || gb <= 0 || gb > 1_000_000)
            {
                return Bad("--free-gb must be a number above zero.");
            }

            goal = gb;
        }

        var included = (options.GetValueOrDefault("include") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        return Emit(_service.ProposeCleanPlan(
            options.GetValueOrDefault("scan-id") ?? "",
            goal,
            included,
            offline: options.ContainsKey("offline")));
    }

    private int Emit(PcctlResult result)
    {
        if (result.Ok)
        {
            output.WriteLine(result.JsonPayload);
        }
        else
        {
            error.WriteLine(result.ErrorMessage);
        }

        return result.ExitCode;
    }

    // Null when an argument is unknown, repeated or has no value, so a typo never runs a command.
    private static Dictionary<string, string>? Options(string[] args, string[] withValue, params string[] switches)
    {
        var found = new Dictionary<string, string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                return null;
            }

            var name = args[i][2..];
            if (switches.Contains(name))
            {
                if (!found.TryAdd(name, ""))
                {
                    return null;
                }
            }
            else if (!withValue.Contains(name) || i + 1 >= args.Length || !found.TryAdd(name, args[++i]))
            {
                return null;
            }
        }

        return found;
    }

    private int Bad(string message)
    {
        error.WriteLine(message);
        return BadArguments;
    }
}
