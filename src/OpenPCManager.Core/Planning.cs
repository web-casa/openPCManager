using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenPCManager.Core;

/// <summary>What the user is asked to approve. Its id changes whenever its content changes.</summary>
public sealed record OperationPlan(IReadOnlyList<PlanEntry> Entries)
{
    public double TotalGb => Math.Round(Entries.Sum(e => e.SizeGb), 1);

    public bool NeedsNetwork => Entries.Any(e => e.NeedsNetwork);

    public double ShortfallGb(double targetGb) => Math.Max(0, Math.Round(targetGb - TotalGb, 1));

    public string Id
    {
        get
        {
            var content = string.Join('\n', Entries
                .Select(e => string.Create(CultureInfo.InvariantCulture, $"{e.Kind}|{e.Id}|{e.SizeGb}"))
                .Order(StringComparer.Ordinal));
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
            return $"{hash[..4]}-{hash[4..8]}";
        }
    }
}

public static class Planner
{
    /// <summary>Builds a plan from the chosen ids. Protected candidates are refused.</summary>
    public static OperationPlan FromSelection(IEnumerable<CleanupCandidate> candidates, IReadOnlySet<string> chosen) =>
        new(candidates
            .Where(c => chosen.Contains(c.Id))
            .Select(c => c.Risk == Risk.Protected
                ? throw new InvalidOperationException($"'{c.Id}' is protected and cannot be planned.")
                : new PlanEntry(c.Id, ActionKind.Clean, c.SizeGb, c.NeedsNetwork))
            .ToList());

    /// <summary>Low-risk items only, plus whatever review items the user ticked one by one.</summary>
    public static OperationPlan Build(IReadOnlyList<CleanupCandidate> candidates, IReadOnlySet<string>? tickedForReview = null) =>
        FromSelection(candidates, candidates
            .Where(c => c.Risk == Risk.Low || (c.Risk == Risk.Review && tickedForReview?.Contains(c.Id) == true))
            .Select(c => c.Id)
            .ToHashSet());
}

public static partial class CommandParser
{
    [GeneratedRegex(@"^\s*(?:释放|腾出|清出|free(?:\s+up)?)\s*(\d{1,4}(?:\.\d+)?)\s*(?:g|gb)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SpaceTarget();

    /// <summary>Understands a few fixed phrases such as "释放 20 GB". No AI involved.</summary>
    public static bool TryParseSpaceTarget(string text, out double targetGb)
    {
        var match = SpaceTarget().Match(text);
        targetGb = match.Success ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        return targetGb > 0;
    }
}
