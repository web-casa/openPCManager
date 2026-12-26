namespace OpenPCManager.Core;

public enum IssueKind { LowDiskSpace, SlowStartup, Leftovers }

/// <summary>The score told as weather. There is deliberately no storm: nothing here is meant to scare.</summary>
public enum Weather { Clear, Fair, Overcast }

public sealed record HealthIssue(IssueKind Kind, int Deduction);

/// <summary>
/// One health check result. Every screen reads from the same instance so that
/// counts and sizes can never disagree between pages.
/// </summary>
public sealed record HealthSnapshot(
    double DiskTotalGb,
    double DiskFreeGb,
    double CleanableGb,
    double NeedsReviewGb,
    int StartupEnabled,
    int StartupSuggested,
    int InstalledApps,
    int Leftovers,
    int BackgroundApps,
    double BackgroundMemoryGb,
    IReadOnlyList<HealthIssue> Issues,
    DateTimeOffset? CheckedAt = null)
{
    public int Score => Math.Clamp(100 - Issues.Sum(i => i.Deduction), 0, 100);

    public Weather Weather => WeatherFor(Score);

    public static Weather WeatherFor(int score) =>
        score >= 90 ? Weather.Clear : score >= 60 ? Weather.Fair : Weather.Overcast;

    public double OtherUsedGb => Math.Max(0, DiskTotalGb - DiskFreeGb - CleanableGb - NeedsReviewGb);

    /// <summary>Builds a deterministic health snapshot from real local measurements.</summary>
    public static HealthSnapshot FromLiveData(
        double diskTotalGb,
        double diskFreeGb,
        double cleanableGb,
        double needsReviewGb,
        int startupEnabled,
        int startupSuggested,
        int installedApps,
        int leftovers,
        int backgroundApps,
        double backgroundMemoryGb,
        DateTimeOffset checkedAt)
    {
        var total = double.IsFinite(diskTotalGb) && diskTotalGb > 0 ? diskTotalGb : 0;
        var free = double.IsFinite(diskFreeGb) && diskFreeGb > 0 ? Math.Min(diskFreeGb, total > 0 ? total : diskFreeGb) : 0;
        var clean = double.IsFinite(cleanableGb) && cleanableGb > 0 ? cleanableGb : 0;
        var review = double.IsFinite(needsReviewGb) && needsReviewGb > 0 ? needsReviewGb : 0;
        var mem = double.IsFinite(backgroundMemoryGb) && backgroundMemoryGb > 0 ? backgroundMemoryGb : 0;

        var issues = new List<HealthIssue>();
        if (total > 0 && (free < 15 || clean >= 5.0))
        {
            issues.Add(new(IssueKind.LowDiskSpace, 10));
        }
        else if (total > 0 && (free < 25 || clean >= 1.0))
        {
            issues.Add(new(IssueKind.LowDiskSpace, 5));
        }

        if (startupSuggested > 0)
        {
            issues.Add(new(IssueKind.SlowStartup, Math.Min(10, startupSuggested * 2)));
        }

        if (leftovers > 0)
        {
            issues.Add(new(IssueKind.Leftovers, Math.Min(10, leftovers * 3)));
        }

        return new HealthSnapshot(
            DiskTotalGb: total,
            DiskFreeGb: free,
            CleanableGb: clean,
            NeedsReviewGb: review,
            StartupEnabled: Math.Max(0, startupEnabled),
            StartupSuggested: Math.Max(0, startupSuggested),
            InstalledApps: Math.Max(0, installedApps),
            Leftovers: Math.Max(0, leftovers),
            BackgroundApps: Math.Max(0, backgroundApps),
            BackgroundMemoryGb: Math.Round(mem, 1),
            Issues: issues,
            CheckedAt: checkedAt);
    }

    /// <summary>Fixed demo data. Nothing is read from the real machine.</summary>
    public static HealthSnapshot Sample { get; } = new(
        DiskTotalGb: 237,
        DiskFreeGb: 8.4,
        CleanableGb: SampleCatalog.TotalOf(Risk.Low),
        NeedsReviewGb: SampleCatalog.TotalOf(Risk.Review),
        StartupEnabled: SampleLists.Startup.Count,
        StartupSuggested: SampleCatalog.Startup.Count,
        InstalledApps: 86,
        Leftovers: SampleCatalog.Leftovers.Count,
        BackgroundApps: SampleLists.BackgroundApps.Count,
        BackgroundMemoryGb: Math.Round(SampleLists.BackgroundApps.Sum(a => a.MemoryGb), 1),
        Issues:
        [
            new(IssueKind.LowDiskSpace, 10),
            new(IssueKind.SlowStartup, 5),
            new(IssueKind.Leftovers, 3),
        ]);
}
