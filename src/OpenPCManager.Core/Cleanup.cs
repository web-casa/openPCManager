namespace OpenPCManager.Core;

public enum Risk { Low, Review, Protected }

/// <summary>Something that takes disk space. Protected entries can be seen but never planned.</summary>
public sealed record CleanupCandidate(
    string Id, double SizeGb, Risk Risk, bool NeedsNetwork, string Path, string RuleId, int Files, bool InUse = false)
{
    /// <summary>The exact size when it comes from a scan; 0 for sample data.</summary>
    public long Bytes { get; init; }
}

public enum ActionKind { Clean, RemoveLeftover, DisableStartup, CloseApp, Uninstall, Restore }

public sealed record PlanEntry(string Id, ActionKind Kind, double SizeGb = 0, bool NeedsNetwork = false, bool NeedsElevation = false)
{
    public long Bytes { get; init; }
    public Risk? Risk { get; init; }
}

/// <summary>Fixed demo data. Nothing is read from the real machine.</summary>
public static class SampleCatalog
{
    public static IReadOnlyList<CleanupCandidate> Candidates { get; } =
    [
        new("temp", 1.8, Risk.Low, false, @"%LocalAppData%\Temp", "windows.temp", 6120),
        new("browser", 1.6, Risk.Low, false, @"%LocalAppData%\Microsoft\Edge\User Data\Default\Cache", "browser.edge.cache", 8412, InUse: true),
        new("logs", 0.9, Risk.Low, false, @"%LocalAppData%\SampleApp\Logs", "app.sample.oldlogs", 214),
        new("appcache", 0.5, Risk.Low, false, @"%LocalAppData%\SampleApp\Cache", "app.sample.cache", 930),
        new("thumbs", 0.4, Risk.Low, false, @"%LocalAppData%\Microsoft\Windows\Explorer", "windows.thumbnails", 18),
        // The only record of what went wrong: never removed without its own tick.
        new("crashdumps", 0.6, Risk.Review, false, @"%LocalAppData%\CrashDumps", "windows.crashdumps", 12),
        new("gradle", 4.9, Risk.Review, true, @"%UserProfile%\.gradle\caches", "dev.gradle.cache", 41200),
        new("npm", 3.8, Risk.Review, true, @"%LocalAppData%\npm-cache", "dev.npm.cache", 67310),
        new("nuget", 2.9, Risk.Review, true, @"%UserProfile%\.nuget\packages", "dev.nuget.packages", 22840),
        new("wsl", 41.2, Risk.Protected, false, @"%LocalAppData%\Packages\…\ext4.vhdx", "protected.wsl", 1),
        new("models", 35.0, Risk.Protected, true, @"%UserProfile%\.ollama\models", "protected.models", 64),
    ];

    public static IReadOnlyList<PlanEntry> Leftovers { get; } =
    [
        new("menu", ActionKind.RemoveLeftover),
        new("autorun", ActionKind.RemoveLeftover),
        new("task", ActionKind.RemoveLeftover, NeedsElevation: true),
    ];

    public static IReadOnlyList<PlanEntry> Startup { get; } =
        [.. SampleLists.Startup.Where(s => s.Suggested).Select(s => s.Entry)];

    public static double TotalOf(Risk risk) => Math.Round(Candidates.Where(c => c.Risk == risk).Sum(c => c.SizeGb), 1);
}
