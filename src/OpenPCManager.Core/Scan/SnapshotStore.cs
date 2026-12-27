using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenPCManager.Core.Scan;

/// <summary>Keeps recent scans in a folder of the app's own, for a week.</summary>
/// <param name="knownFolder">The same lookup the scanner uses, to check what a stored scan claims.</param>
public sealed class SnapshotStore(string folder, TimeProvider clock, Func<string, string?> knownFolder)
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(7);
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "openPCManager", "scans");

    public void Save(ScanSnapshot snapshot)
    {
        Directory.CreateDirectory(folder);
        Prune();
        var target = PathOf(snapshot.ScanId);
        File.WriteAllText(target + ".tmp", JsonSerializer.Serialize(snapshot, Options));
        File.Move(target + ".tmp", target, overwrite: true);
    }

    /// <summary>Null when there is no such scan, it is too old or the file cannot be understood.</summary>
    public ScanSnapshot? Load(Guid scanId)
    {
        try
        {
            var snapshot = JsonSerializer.Deserialize<ScanSnapshot>(File.ReadAllText(PathOf(scanId)), Options);
            return snapshot is not null && snapshot.ScanId == scanId && IsWellFormed(snapshot)
                && clock.GetUtcNow() - snapshot.StartedAt is var age && age <= Keep && age >= -MaxClockSkew
                ? snapshot
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A stored scan is only used by the user who made it and only while its rules are still ours,
    /// so an edited file cannot turn a review item into a low-risk one. Its folders must be this
    /// user's and every file one its rule reaches, so it cannot add files to a finding either.
    /// </summary>
    public ScanSnapshot? LoadFor(Guid scanId, string userId, IReadOnlyList<ScanRule> rules) =>
        Load(scanId) is { } snapshot && snapshot.User == userId
            && snapshot.Candidates.All(c => rules.Contains(c.Rule)
                && c.Bases.All(b => string.Equals(b.Path, knownFolder(b.Token), StringComparison.OrdinalIgnoreCase))
                && c.Files.All(f => Scanner.Reaches(c.Rule, knownFolder, f.Path)))
            ? snapshot
            : null;

    /// <summary>Lists valid, non-expired scans belonging to <paramref name="userId"/>, newest first.</summary>
    public IReadOnlyList<ScanSnapshot> ListFor(string userId, IReadOnlyList<ScanRule> rules, int maxCount = 20)
    {
        var limit = Math.Clamp(maxCount, 1, 50);
        try
        {
            if (!Directory.Exists(folder))
            {
                return [];
            }

            var snapshots = new List<ScanSnapshot>();
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
            {
                var stem = Path.GetFileNameWithoutExtension(file);
                if (!Guid.TryParseExact(stem, "N", out var scanId))
                {
                    continue;
                }

                if (LoadFor(scanId, userId, rules) is { } snapshot)
                {
                    snapshots.Add(snapshot);
                }
            }

            return snapshots
                .OrderByDescending(s => s.StartedAt)
                .Take(limit)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // Valid JSON can still be an incomplete or edited scan: nothing may be missing, enums must be
    // known, a rule or path appears once, link counts are non-negative and every file is below its candidate's folder.
    private static bool IsWellFormed(ScanSnapshot snapshot) =>
        snapshot is { User: not null, RulesVersion: not null, Candidates: not null, Skipped: not null }
        && Enum.IsDefined(snapshot.Status)
        && snapshot.Skipped.All(s => s is { Path: not null } && Enum.IsDefined(s.Reason))
        && snapshot.Candidates.All(c => c is { Rule: { Id: not null, Targets.Count: > 0 }, Bases: not null, Files: not null }
            && Enum.IsDefined(c.Rule.Risk)
            && Enum.IsDefined(c.Rule.Action)
            && c.Rule.Targets.All(t => t is { Root: not null, Pattern: not null })
            && c.Bases.All(b => b is { Token: not null, Path: not null }
                && c.Rule.Targets.Any(t => t.Root.StartsWith(b.Token + "\\", StringComparison.OrdinalIgnoreCase)))
            && c.Files.All(f => f is { Path: not null, Facts: { Bytes: >= 0, Links: >= 0 } } && c.BaseOf(f.Path) is not null))
        && snapshot.Candidates.Select(c => c.Rule.Id).Distinct().Count() == snapshot.Candidates.Count
        && UniquePaths(snapshot.Candidates);

    private static bool UniquePaths(IReadOnlyList<ScanCandidate> candidates)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return candidates.All(c => c.Files.All(f => seen.Add(f.Path)));
    }

    /// <summary>
    /// Deletes scans past their week. Only files this class wrote: a scan id as the name,
    /// including one left half written.
    /// </summary>
    public void Prune()
    {
        var directory = new DirectoryInfo(folder);
        if (!directory.Exists)
        {
            return;
        }

        foreach (var file in directory.EnumerateFiles())
        {
            var name = file.Name;
            var stem = name.EndsWith(".json.tmp", StringComparison.OrdinalIgnoreCase) ? name[..^9]
                : name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name[..^5]
                : null;
            if (Guid.TryParseExact(stem, "N", out _) && clock.GetUtcNow().UtcDateTime - file.LastWriteTimeUtc > Keep)
            {
                try
                {
                    file.Delete();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Still in use: the next scan tries again.
                }
            }
        }
    }

    private string PathOf(Guid scanId) => Path.Combine(folder, scanId.ToString("N") + ".json");
}
