using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Cli;

/// <summary>
/// The commands of pcctl. Standard output is JSON only; anything else goes to standard error.
/// User names and full paths are left out unless asked for.
/// </summary>
public sealed class CliRunner(
    Scanner scanner, SnapshotStore store, IReadOnlyList<ScanRule> rules, string userId, string userName,
    TextWriter output, TextWriter error)
{
    public const int SchemaVersion = 1;
    public const int Ok = 0, Partial = 1, BadArguments = 2, Failed = 3;

    private const string Usage = """
        pcctl scan
        pcctl clean inspect --scan-id <id> --candidate-id <id> [--paths] [--limit <n>]
        pcctl plan --scan-id <id> [--free-gb <n>] [--include <candidate-id>,...] [--offline]

        pcctl reads and proposes. Cleaning is approved in the openPCManager window only.
        """;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public int Run(string[] args, CancellationToken cancel = default)
    {
        try
        {
            return args switch
            {
                ["scan", .. var rest] when Options(rest, []) is { } => Scan(cancel),
                ["clean", "inspect", .. var rest] when Options(rest, ["scan-id", "candidate-id", "limit"], "paths") is { } o => Inspect(o),
                ["plan", .. var rest] when Options(rest, ["scan-id", "free-gb", "include"], "offline") is { } o => Plan(o),
                _ => Bad(Usage),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The message of a file error contains its path, so only the kind is reported.
            error.WriteLine($"Failed: {e.GetType().Name}");
            return Failed;
        }
    }

    private int Scan(CancellationToken cancel)
    {
        var snapshot = scanner.Scan(rules, userId, ScanRules.Version, cancel);
        store.Save(snapshot);
        Write(new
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
        return snapshot.Status == ScanStatus.Complete ? Ok : Partial;
    }

    private int Inspect(Dictionary<string, string> options)
    {
        var limit = 50;
        if (options.TryGetValue("limit", out var text) && (!int.TryParse(text, CultureInfo.InvariantCulture, out limit) || limit < 0))
        {
            return Bad("--limit must be a whole number.");
        }

        if (Find(options) is not { } snapshot)
        {
            return Bad("No such scan. Run 'pcctl scan' again.");
        }

        var candidate = snapshot.Candidates.FirstOrDefault(c => ScanCandidate.PublicId(snapshot.ScanId, c.Rule.Id) == options.GetValueOrDefault("candidate-id"));
        if (candidate is null)
        {
            return Bad("No such candidate in this scan.");
        }

        var paths = options.ContainsKey("paths");
        Write(new
        {
            SchemaVersion,
            Kind = "candidate",
            snapshot.ScanId,
            snapshot.Status,
            Candidate = Summary(snapshot.ScanId, candidate),
            Files = candidate.Files.OrderByDescending(f => f.Facts.Bytes).Take(limit).Select(f => new
            {
                Path = paths ? Shown(candidate, f.Path) : null,
                f.Facts.Bytes,
                f.Facts.ModifiedUtc,
                f.FreesSpace,
            }),
        });
        return snapshot.Status == ScanStatus.Complete ? Ok : Partial;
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

        if (Find(options) is not { } snapshot)
        {
            return Bad("No such scan. Run 'pcctl scan' again.");
        }

        var offline = options.ContainsKey("offline");
        var all = snapshot.Candidates.ToDictionary(c => ScanCandidate.PublicId(snapshot.ScanId, c.Rule.Id));
        var included = (options.GetValueOrDefault("include") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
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
        long? goalBytes = goal is { } g ? (long)(g * 1024 * 1024 * 1024) : null;
        Write(new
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
        return snapshot.Status == ScanStatus.Complete ? Ok : Partial;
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

    private ScanSnapshot? Find(Dictionary<string, string> options) =>
        Guid.TryParse(options.GetValueOrDefault("scan-id"), out var id) ? store.LoadFor(id, userId, rules) : null;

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

    private void Write(object result) => output.WriteLine(JsonSerializer.Serialize(result, Json));

    private int Bad(string message)
    {
        error.WriteLine(message);
        return BadArguments;
    }
}
