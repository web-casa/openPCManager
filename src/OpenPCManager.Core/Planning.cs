using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenPCManager.Core;

/// <summary>What the user is asked to approve. Its id changes whenever its content changes.</summary>
public sealed record OperationPlan(IReadOnlyList<PlanEntry> Entries)
{
    public const double BytesPerGb = 1024.0 * 1024 * 1024;

    /// <summary>The scan this plan was made from, or null for sample data.</summary>
    public Guid? ScanId { get; init; }

    /// <summary>The content hash of that scan, bound at approval time.</summary>
    public string? SnapshotHash { get; init; }

    /// <summary>How complete that scan was; anything but complete has to be said next to the list.</summary>
    public Scan.ScanStatus? ScanStatus { get; init; }

    /// <summary>What the plan would free, when it was worked out from a scan.</summary>
    public long? ExactBytes { get; init; }

    public double UnroundedGb => ExactBytes is { } bytes ? bytes / BytesPerGb : Entries.Sum(e => e.SizeGb);

    public double TotalGb => Math.Round(UnroundedGb, 1);

    public bool NeedsNetwork => Entries.Any(e => e.NeedsNetwork);

    // From the unrounded total and rounded up, so a small remaining gap is never reported as "reached".
    public double ShortfallGb(double targetGb) =>
        targetGb - UnroundedGb is var gap && gap > 1e-9 ? Math.Ceiling(Math.Round(gap * 10, 6)) / 10 : 0;

    public string ContentHash()
    {
        var content = string.Join('\n', Entries
            .Select(e => string.Create(CultureInfo.InvariantCulture, $"{e.Kind}|{e.Id}|{e.SizeGb}|{e.Bytes}|{e.Risk}|{e.NeedsNetwork}|{e.NeedsElevation}"))
            .Order(StringComparer.Ordinal));
        // A plan from a scan is bound to that scan's content hash and exact byte total.
        if (ScanId is { } scan)
        {
            content += string.Create(CultureInfo.InvariantCulture, $"\n{scan:N}|{SnapshotHash}|{ExactBytes}");
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    }

    public string Id
    {
        get
        {
            var hash = ContentHash();
            return $"{hash[..4]}-{hash[4..8]}";
        }
    }
}

public static class Planner
{
    /// <summary>
    /// What may be ticked before the user has looked: low-risk files, and leftovers of the current
    /// user that can be backed up. Anything needing administrator rights waits for its own tick.
    /// </summary>
    public static bool IsSelectedByDefault(PlanEntry entry) => entry.Kind switch
    {
        ActionKind.Clean => (entry.Risk ?? SampleCatalog.Candidates.FirstOrDefault(c => c.Id == entry.Id)?.Risk) == Risk.Low,
        ActionKind.RemoveLeftover => !entry.NeedsElevation,
        _ => false,
    };

    /// <summary>Builds a plan from the chosen ids. Protected candidates are refused.</summary>
    public static OperationPlan FromSelection(IEnumerable<CleanupCandidate> candidates, IReadOnlySet<string> chosen) =>
        new(candidates
            .Where(c => chosen.Contains(c.Id))
            .Select(c => c.Risk == Risk.Protected
                ? throw new InvalidOperationException($"'{c.Id}' is protected and cannot be planned.")
                : new PlanEntry(c.Id, ActionKind.Clean, c.SizeGb, c.NeedsNetwork) { Bytes = c.Bytes, Risk = c.Risk })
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
    [GeneratedRegex(@"^\s*(?:释放|腾出|清出|free(?:\s+up)?)\s*([0-9]{1,6}(?:\.[0-9]+)?)\s*(?:g|gb)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SpaceTarget();

    /// <summary>Understands a few fixed phrases such as "释放 20 GB". No AI involved.</summary>
    public static bool TryParseSpaceTarget(string text, out double targetGb)
    {
        var match = SpaceTarget().Match(SpaceGoal.ToHalfWidth(text));
        targetGb = 0;
        return match.Success && SpaceGoal.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out targetGb);
    }
}

public static class SpaceGoal
{
    public const double MaxGb = 100_000;

    /// <summary>A typed goal in GB. Anything that is not a number above zero is refused.</summary>
    public static bool TryParse(string text, CultureInfo culture, out double gb)
    {
        if (double.TryParse(ToHalfWidth(text), NumberStyles.Float, culture, out gb) && gb > 0 && gb <= MaxGb)
        {
            return true;
        }

        gb = 0;
        return false;
    }

    // Chinese input methods can type full-width digits and letters.
    public static string ToHalfWidth(string text) => string.Create(text.Length, text, static (span, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            span[i] = source[i] switch
            {
                >= '\uFF01' and <= '\uFF5E' => (char)(source[i] - 0xFEE0),
                '\u3000' => ' ',
                var other => other,
            };
        }
    });
}
