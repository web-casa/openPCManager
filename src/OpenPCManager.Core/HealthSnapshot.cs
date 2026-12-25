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
    IReadOnlyList<HealthIssue> Issues)
{
    public int Score => Math.Clamp(100 - Issues.Sum(i => i.Deduction), 0, 100);

    public Weather Weather => WeatherFor(Score);

    public static Weather WeatherFor(int score) =>
        score >= 90 ? Weather.Clear : score >= 60 ? Weather.Fair : Weather.Overcast;

    public double OtherUsedGb => DiskTotalGb - DiskFreeGb - CleanableGb - NeedsReviewGb;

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
