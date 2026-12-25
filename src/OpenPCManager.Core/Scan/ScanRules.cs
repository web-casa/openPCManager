namespace OpenPCManager.Core.Scan;

/// <summary>
/// The few rules written for this project. Each names one narrow folder; none covers documents,
/// sign-ins, chat history, source code, models or virtual disks.
/// </summary>
public static class ScanRules
{
    public const string Version = "1";

    public static IReadOnlyList<ScanRule> Default { get; } =
    [
        // Files written in the last day may belong to something that is still running.
        new("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp", MinAgeDays: 1),
        new("browser.edge.cache", Risk.Low, false, @"%LocalAppData%\Microsoft\Edge\User Data\Default\Cache"),
        new("browser.chrome.cache", Risk.Low, false, @"%LocalAppData%\Google\Chrome\User Data\Default\Cache"),
        new("windows.thumbnails", Risk.Low, false, @"%LocalAppData%\Microsoft\Windows\Explorer", "thumbcache_*.db", Recurse: false),
        new("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false),
        new("dev.npm.cache", Risk.Review, true, @"%LocalAppData%\npm-cache\_cacache"),
        new("dev.gradle.cache", Risk.Review, true, @"%UserProfile%\.gradle\caches"),
        new("dev.nuget.packages", Risk.Review, true, @"%UserProfile%\.nuget\packages"),
    ];
}
