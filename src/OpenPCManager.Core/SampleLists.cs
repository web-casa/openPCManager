namespace OpenPCManager.Core;

public sealed record BackgroundApp(string Id, double MemoryGb, int CpuPercent);

public enum StartupImpact { High, Medium, Low }

public enum StartupSource { Registry, Folder, Task }

public sealed record StartupItem(string Id, StartupImpact Impact, StartupSource Source, bool Suggested = false)
{
    public PlanEntry Entry => new(Id, ActionKind.DisableStartup, NeedsElevation: Source == StartupSource.Task);
}

public sealed record InstalledApp(string Id, double SizeGb, int DaysUnused, bool FromStore = false);

/// <summary>Why something is called a leftover: where it is, and what it points to that no longer exists.</summary>
public sealed record LeftoverEvidence(string Id, string Location, string MissingTarget);

/// <param name="RestoreDaysLeft">Null when there is nothing to restore, because the files are rebuilt when needed.</param>
public sealed record HistoryRecord(string Id, int DaysAgo, TimeOnly At, int Items, double SizeGb, int? RestoreDaysLeft);

/// <summary>Fixed demo data for the pages that list things. Nothing is read from the real machine.</summary>
public static class SampleLists
{
    public static IReadOnlyList<BackgroundApp> BackgroundApps { get; } =
    [
        new("chat", 0.9, 3),
        new("browser", 0.6, 1),
        new("games", 0.4, 2),
        new("sync", 0.2, 0),
    ];

    public static IReadOnlyList<StartupItem> Startup { get; } =
    [
        new("sync", StartupImpact.High, StartupSource.Registry, Suggested: true),
        new("music", StartupImpact.Medium, StartupSource.Registry, Suggested: true),
        new("games", StartupImpact.High, StartupSource.Registry, Suggested: true),
        new("chat", StartupImpact.Medium, StartupSource.Folder, Suggested: true),
        new("input", StartupImpact.Low, StartupSource.Registry),
        new("audio", StartupImpact.Low, StartupSource.Registry),
        new("touchpad", StartupImpact.Low, StartupSource.Registry),
        new("graphics", StartupImpact.Medium, StartupSource.Task),
        new("password", StartupImpact.Low, StartupSource.Registry),
        new("vpn", StartupImpact.Low, StartupSource.Registry),
        new("backup", StartupImpact.Medium, StartupSource.Task),
        new("notes", StartupImpact.Low, StartupSource.Folder),
        new("clipboard", StartupImpact.Low, StartupSource.Registry),
        new("printer", StartupImpact.Low, StartupSource.Task),
    ];

    /// <summary>Only the largest; the sample PC has more apps than this list shows.</summary>
    public static IReadOnlyList<InstalledApp> Apps { get; } =
    [
        new("games", 18.4, 96),
        new("video", 9.6, 141),
        new("editor", 4.2, 0),
        new("office", 3.8, 1),
        new("browser", 1.2, 0),
        new("chat", 1.1, 0, FromStore: true),
        new("photo", 0.9, 62, FromStore: true),
        new("music", 0.4, 12, FromStore: true),
        new("sync", 0.3, 0),
        new("vpn", 0.2, 34),
    ];

    public static IReadOnlyList<LeftoverEvidence> Evidence { get; } =
    [
        new("menu", @"HKCU\Software\Classes\*\shell\SampleZip", @"C:\Program Files\SampleZip\zip.exe"),
        new("autorun", @"HKCU\…\CurrentVersion\Run\SampleUpdater", @"%LocalAppData%\SampleUpdater\update.exe"),
        new("task", @"\SampleVendor\DailyCheck", @"C:\Program Files\SampleVendor\check.exe"),
    ];

    public static IReadOnlyList<HistoryRecord> History { get; } =
    [
        new("startup", 0, new(9, 42), 2, 0, 30),
        new("cache", 0, new(9, 41), 5, 3.1, null),
        new("leftover", 3, new(20, 15), 4, 0, 27),
        new("dumps", 3, new(20, 12), 9, 0.7, 27),
        new("uninstall", 11, new(14, 3), 1, 2.6, null),
        new("cache", 18, new(8, 55), 4, 2.4, null),
    ];
}