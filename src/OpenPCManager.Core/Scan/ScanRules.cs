namespace OpenPCManager.Core.Scan;

/// <summary>
/// The few rules written for this project. Each names one narrow folder; none covers documents,
/// sign-ins, chat history, source code, models or virtual disks.
/// </summary>
public static class ScanRules
{
    public const string Version = "6";

    /// <summary>
    /// Whether a folder name directly below a known folder says enough: plain, or with a wildcard
    /// only after four fixed characters ("Discord*"), so it can never stand for most of what is there.
    /// </summary>
    public static bool NamesEnough(string folder) => folder.IndexOfAny(['*', '?']) is -1 or >= 4;

    public static IReadOnlyList<ScanRule> Default { get; } =
    [
        // Files written in the last day may belong to something that is still running.
        new("windows.temp", Risk.Low, false, @"%LocalAppData%\Temp", MinAgeDays: 1),
        Browser("browser.edge.cache", @"%LocalAppData%\Microsoft\Edge\User Data"),
        Browser("browser.chrome.cache", @"%LocalAppData%\Google\Chrome\User Data"),
        new("windows.thumbnails", Risk.Low, false, @"%LocalAppData%\Microsoft\Windows\Explorer", "thumbcache_*.db", Recurse: false),
        new("windows.crashdumps", Risk.Review, false, @"%LocalAppData%\CrashDumps", "*.dmp", Recurse: false, Action: CleanAction.Quarantine),
        new("dev.npm.cache", Risk.Review, true, @"%LocalAppData%\npm-cache\_cacache"),
        new("dev.gradle.cache", Risk.Review, true, @"%UserProfile%\.gradle\caches"),
        new("dev.nuget.packages", Risk.Review, true, @"%UserProfile%\.nuget\packages"),
        // Modern dev & Chinese-app caches/logs added in v0.2 M1 (strictly cache/log folders only).
        new("dev.uv.cache", Risk.Review, true, @"%LocalAppData%\uv\cache"),
        new("dev.poetry.cache", Risk.Review, true, @"%LocalAppData%\pypoetry\Cache"),
        new("dev.windsurf.cache", Risk.Review, false,
        [
            new(@"%AppData%\Windsurf\Cache"),
            new(@"%AppData%\Windsurf\CachedData"),
            new(@"%AppData%\Windsurf\Code Cache"),
            new(@"%AppData%\Windsurf\GPUCache"),
        ], 0),
        new("dev.zed.logs", Risk.Low, false, @"%LocalAppData%\Zed\logs"),
        new("app.qqnt.logs", Risk.Low, false, @"%AppData%\QQ\Logs"),
        new("app.dingtalk.logs", Risk.Low, false, @"%AppData%\DingTalk\log"),
        new("app.feishu.logs", Risk.Low, false, @"%AppData%\LarkShell\sdk_storage\log"),
        new("app.bilibili.cache", Risk.Low, false, @"%LocalAppData%\bilibili\Cache"),
        new("app.neteasemusic.cache", Risk.Low, false, @"%LocalAppData%\NetEase\CloudMusic\Cache\Cache"),
        // Productivity, design & modern dev caches/logs added in v0.4 M3 (strictly cache/log folders only).
        new("app.obsidian.cache", Risk.Low, false,
        [
            new(@"%AppData%\obsidian\Cache"),
            new(@"%AppData%\obsidian\Code Cache"),
            new(@"%AppData%\obsidian\GPUCache"),
        ], 0),
        new("app.figma.cache", Risk.Low, false,
        [
            new(@"%AppData%\Figma\Cache"),
            new(@"%AppData%\Figma\Code Cache"),
            new(@"%AppData%\Figma\GPUCache"),
        ], 0),
        new("dev.scoop.cache", Risk.Review, true, @"%UserProfile%\scoop\cache"),
        new("dev.ruff.cache", Risk.Low, false, @"%LocalAppData%\ruff\cache"),
        new("dev.pipx.logs", Risk.Low, false, @"%LocalAppData%\pipx\Logs"),
        new("dev.turbo.cache", Risk.Low, false, @"%LocalAppData%\turbo\cache"),
        // Developer, creative & Windows diagnostic caches/logs added in v0.5 M1 (strictly cache/log folders only).
        new("dev.cursor.logs", Risk.Low, false, @"%AppData%\Cursor\logs"),
        new("dev.vcpkg.archives", Risk.Review, true, @"%LocalAppData%\vcpkg\archives"),
        new("dev.sccache.cache", Risk.Low, false, @"%LocalAppData%\Mozilla\sccache\cache"),
        new("dev.ccache.cache", Risk.Low, false, @"%LocalAppData%\ccache"),
        new("dev.winget.logs", Risk.Low, false, @"%LocalAppData%\Packages\Microsoft.DesktopAppInstaller_8wekyb3d8bbwe\LocalState\DiagOutputDir", "*.log"),
        new("dev.jetbrains.caches", Risk.Review, false, @"%LocalAppData%\JetBrains\*\caches"),
        new("app.typora.cache", Risk.Low, false,
        [
            new(@"%AppData%\Typora\Cache"),
            new(@"%AppData%\Typora\Code Cache"),
            new(@"%AppData%\Typora\GPUCache"),
        ], 0),
        new("app.insomnia.cache", Risk.Low, false,
        [
            new(@"%AppData%\Insomnia\Cache"),
            new(@"%AppData%\Insomnia\Code Cache"),
            new(@"%AppData%\Insomnia\GPUCache"),
        ], 0),
        new("app.element.cache", Risk.Low, false,
        [
            new(@"%AppData%\Element\Cache"),
            new(@"%AppData%\Element\Code Cache"),
            new(@"%AppData%\Element\GPUCache"),
        ], 0),
        new("app.windows.wer.user", Risk.Low, false,
        [
            new(@"%LocalAppData%\Microsoft\Windows\WER\ReportArchive"),
            new(@"%LocalAppData%\Microsoft\Windows\WER\ReportQueue"),
        ], 0),
    ];

    // Every profile's caches, and nothing that holds sign-ins, history or what sites have stored.
    private static ScanRule Browser(string id, string userData) => new(
        id, Risk.Low, false,
        [new(userData + @"\*\Cache"), new(userData + @"\*\Code Cache"), new(userData + @"\*\GPUCache")], 0);
}
