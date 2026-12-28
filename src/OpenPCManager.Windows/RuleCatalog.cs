using OpenPCManager.Core;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Windows;

/// <summary>
/// Every rule this build scans with: the ones written for this project and the Winapp2 entries
/// that were read one by one. Entries not listed here are never used.
/// </summary>
public static class RuleCatalog
{
    /// <summary>What was looked at for each entry is in docs/rules.md.</summary>
    public static IReadOnlyList<Winapp2Choice> Choices { get; } =
    [
        new("Microsoft DirectX Shader Cache", "windows.shadercache", Risk.Low, false),
        new("NVIDIA Shader Cache", "gpu.nvidia.cache", Risk.Low, false),
        new("Mozilla Firefox Caches", "browser.firefox.cache", Risk.Low, false),
        new("Discord", "app.discord.cache", Risk.Low, false),
        new("Slack", "app.slack.cache", Risk.Low, false),
        new("Microsoft Teams (new)", "app.teams.cache", Risk.Review, false),
        new("Tencent WeChat", "app.wechat.logs", Risk.Low, false),
        new("Tencent WeChat Work", "app.wxwork.logs", Risk.Low, false),
        new("Microsoft VS Code", "dev.vscode.cache", Risk.Review, false),
        new("Cursor Cache", "dev.cursor.cache", Risk.Review, false),
        new("JetBrains IDE Logs", "dev.jetbrains.logs", Risk.Low, false),
        new("pip Cache", "dev.pip.cache", Risk.Review, true),
        new("Yarn Cache", "dev.yarn.cache", Risk.Review, true),
        new("pnpm Store", "dev.pnpm.store", Risk.Review, true),
        new("Cargo Download Cache", "dev.cargo.cache", Risk.Review, true),
        new("Go Build Cache", "dev.go.cache", Risk.Review, false),
        new("Electron Download Cache", "dev.electron.cache", Risk.Review, true),
        new("Bun Cache", "dev.bun.cache", Risk.Review, true),
        new("Deno Cache", "dev.deno.cache", Risk.Review, true),
        // Browsers, GPUs, gaming, developer tools, media and productivity added in v0.2 M1.
        new("Vivaldi Caches", "browser.vivaldi.cache", Risk.Low, false),
        new("Brave Caches", "browser.brave.cache", Risk.Low, false),
        new("Opera Caches", "browser.opera.cache", Risk.Low, false),
        new("Opera GX Caches", "browser.operagx.cache", Risk.Low, false),
        new("Arc Caches", "browser.arc.cache", Risk.Low, false),
        new("LibreWolf Caches", "browser.librewolf.cache", Risk.Low, false),
        new("AMD", "gpu.amd.cache", Risk.Low, false),
        new("Intel Shader Cache", "gpu.intel.cache", Risk.Low, false),
        new("Steam", "game.steam.cache", Risk.Low, false),
        new("Epic Games Launcher", "game.epic.cache", Risk.Low, false),
        new("Battle.net", "game.battlenet.cache", Risk.Low, false),
        new("EA App", "game.ea.cache", Risk.Low, false),
        new("Riot Client", "game.riot.logs", Risk.Low, false),
        new("Docker Desktop Cache", "dev.docker.cache", Risk.Review, false),
        new("Docker Desktop Logs", "dev.docker.logs", Risk.Low, false),
        new("Flutter Pub Cache", "dev.flutter.pubcache", Risk.Review, true),
        new("Composer Dependency Manager for PHP", "dev.composer.cache", Risk.Review, true),
        new("GitHub Desktop", "dev.githubdesktop.cache", Risk.Low, false),
        new("Microsoft Visual Studio", "dev.visualstudio.cache", Risk.Review, false),
        new("Postman", "dev.postman.cache", Risk.Low, false),
        new("Android Studio", "dev.androidstudio.logs", Risk.Low, false),
        new("Spotify", "app.spotify.cache", Risk.Review, false),
        new("OBS Studio", "app.obs.cache", Risk.Review, false),
        new("Notion", "app.notion.cache", Risk.Review, false),
        new("GIMP", "app.gimp.temp", Risk.Low, false),
        new("Kingsoft Office", "app.wps.cache", Risk.Low, false),
        new("VLC Media Player", "app.vlc.logs", Risk.Low, false),
        new("Zoom", "app.zoom.logs", Risk.Low, false),
        // Curated utilities, media, email & Adobe caches/logs added in v0.4 M3.
        new("Microsoft PowerToys", "app.powertoys.logs", Risk.Low, false),
        new("Thunderbird Caches", "app.thunderbird.cache", Risk.Low, false),
        new("HandBrake", "app.handbrake.logs", Risk.Low, false),
        new("Audacity", "app.audacity.logs", Risk.Low, false),
        new("LibreOffice", "app.libreoffice.logs", Risk.Low, false),
        new("qBittorrent", "app.qbittorrent.cache", Risk.Low, false),
        new("PotPlayer", "app.potplayer.logs", Risk.Low, false),
        new("Krita", "app.krita.cache", Risk.Low, false),
        new("Adobe Acrobat Reader", "app.acrobatreader.cache", Risk.Low, false),
        new("Adobe Creative Cloud", "app.adobecc.logs", Risk.Low, false),
        // Curated editors, media, sync & browser caches/logs added in v0.5 M1.
        new("Notepad++", "app.notepadpp.logs", Risk.Low, false),
        new("SumatraPDF", "app.sumatrapdf.cache", Risk.Low, false),
        new("mpv", "app.mpv.cache", Risk.Low, false),
        new("Calibre", "app.calibre.cache", Risk.Low, false),
        new("Plex", "app.plex.cache", Risk.Low, false),
        new("Kodi", "app.kodi.cache", Risk.Low, false),
        new("Stremio", "app.stremio.cache", Risk.Low, false),
        new("Corsair iCue", "app.icue.logs", Risk.Low, false),
        new("Nextcloud", "app.nextcloud.logs", Risk.Low, false),
        new("TIDAL", "app.tidal.cache", Risk.Low, false),
        new("Waterfox Caches", "browser.waterfox.cache", Risk.Low, false),
        new("Zen Caches", "browser.zen.cache", Risk.Low, false),
    ];

    /// <summary>The reviewed entries, as shipped inside this assembly.</summary>
    public static string ReviewedText()
    {
        using var stream = typeof(RuleCatalog).Assembly.GetManifestResourceStream("winapp2-reviewed.ini")
            ?? throw new InvalidOperationException("The reviewed rules are missing from the build.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static readonly Lazy<IReadOnlyList<ScanRule>> Everything =
        new(() => [.. ScanRules.Default, .. Winapp2Rules.Read(ReviewedText(), Choices)]);

    private static readonly Lazy<HashSet<string>> CoreIds =
        new(() => ScanRules.Default.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>Core rule ids shipped in <see cref="ScanRules.Default"/>; signed packs can never override these.</summary>
    public static IReadOnlySet<string> CoreProtectedRuleIds => CoreIds.Value;

    /// <summary>
    /// Every rule, all of them scanned on every PC: a folder that is not there gives nothing. The
    /// entries' own installed-program checks are not used, as they could only hide files.
    /// </summary>
    public static IReadOnlyList<ScanRule> All => Everything.Value;

    /// <summary>Merges a cryptographically verified rule pack on top of the immutable built-in core rules.</summary>
    public static IReadOnlyList<ScanRule> MergeWithPack(VerifiedRulePack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var packIds = pack.PackRules.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var retainedBuiltIn = All
            .Where(r => CoreProtectedRuleIds.Contains(r.Id) || !packIds.Contains(r.Id));
        return [.. retainedBuiltIn, .. pack.PackRules];
    }

    /// <summary>Loads the active verified rule pack from disk, falling back to built-in rules on any error.</summary>
    public static ActiveRuleSet LoadActive(string? storePath = null, TimeProvider? clock = null) =>
        new RulePackStore(storePath, clock: clock).LoadActive();
}
