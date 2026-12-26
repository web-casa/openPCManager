using System.Text.Json;

namespace OpenPCManager.Core.Scan;

public enum PlanFileProblem { None, NotAPlan, ScanGone, Mismatch, Empty }

public sealed record PlanFileResult(OperationPlan? Plan, PlanFileProblem Problem, ScanSnapshot? Snapshot = null);

/// <summary>
/// Opens what <c>pcctl plan</c> printed. The file is a suggestion from outside: only the scan it
/// refers to and the ids it picks are read. Names, sizes and risk all come from the scan stored on
/// this PC, so an edited number changes nothing and an unknown id opens nothing.
/// </summary>
public static class PlanFile
{
    public const int MaxBytes = 64 * 1024;

    public static PlanFileResult Open(string path, SnapshotStore store, IReadOnlyList<ScanRule> rules, string userId)
    {
        if (Read(path) is not { } asked)
        {
            return new(null, PlanFileProblem.NotAPlan);
        }

        if (store.LoadFor(asked.ScanId, userId, rules) is not { } snapshot)
        {
            return new(null, PlanFileProblem.ScanGone);
        }

        var offered = snapshot.Candidates
            .Where(c => c.Rule.Risk != Risk.Protected)
            .ToDictionary(c => ScanCandidate.PublicId(snapshot.ScanId, c.Rule.Id), c => c.Rule.Id);
        if (asked.RulesVersion != snapshot.RulesVersion || !asked.CandidateIds.All(offered.ContainsKey))
        {
            return new(null, PlanFileProblem.Mismatch);
        }

        return asked.CandidateIds.Count == 0
            ? new(null, PlanFileProblem.Empty)
            : new(ScanPlans.Plan(snapshot, asked.CandidateIds.Select(id => offered[id]).ToHashSet()), PlanFileProblem.None, snapshot);
    }

    private sealed record Asked(Guid ScanId, string RulesVersion, IReadOnlyList<string> CandidateIds);

    // Null for anything that is not a small JSON file of the expected shape.
    private static Asked? Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (!stream.CanSeek || stream.Length > MaxBytes)
            {
                return null;
            }

            // The reader follows a byte order mark: Windows PowerShell redirects as UTF-16.
            using var reader = new StreamReader(stream);
            using var json = JsonDocument.Parse(reader.ReadToEnd());
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var number) || number != 1
                || Text(root, "kind") != "plan"
                || !Guid.TryParse(Text(root, "scanId"), out var scanId)
                || Text(root, "rulesVersion") is not { } rulesVersion
                || !root.TryGetProperty("candidateIds", out var list) || list.ValueKind != JsonValueKind.Array
                || list.EnumerateArray().Any(id => id.ValueKind != JsonValueKind.String))
            {
                return null;
            }

            return new(scanId, rulesVersion, list.EnumerateArray().Select(id => id.GetString()!).ToList());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
