using System.Diagnostics;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

/// <summary>
/// The shipped rules and the folders with wildcards. Everything is scanned inside a made-up user
/// folder under the temp directory.
/// </summary>
public sealed class RuleTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-rules-");
    private readonly List<string> _junctions = [];

    public void Dispose()
    {
        foreach (var junction in _junctions)
        {
            Directory.Delete(junction);
        }

        _root.Delete(recursive: true);
    }

    private string? Folder(string token) => token.ToUpperInvariant() switch
    {
        "%LOCALAPPDATA%" => Path.Combine(_root.FullName, "local"),
        "%APPDATA%" => Path.Combine(_root.FullName, "roaming"),
        "%USERPROFILE%" => Path.Combine(_root.FullName, "profile"),
        _ => null,
    };

    private string Write(string relative)
    {
        var path = Path.Combine(_root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[16]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-3));
        return path;
    }

    private Scanner Scanner() => new(new FileReader(), Folder, TimeProvider.System);

    private SnapshotStore Store() => new(Path.Combine(_root.FullName, "scans"), TimeProvider.System, Folder);

    // A junction to the "elsewhere" folder, removed before the rest so nothing is followed.
    private void Junction(string link)
    {
        var start = new ProcessStartInfo("cmd.exe") { CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "/c", "mklink", "/J", link, Path.Combine(_root.FullName, "elsewhere") })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        _junctions.Add(link);
    }

    private ScanSnapshot Scan(params ScanRule[] rules) =>
        Scanner().Scan(rules, "tester", "test", TestContext.Current.CancellationToken);

    private List<string> Found(ScanSnapshot snapshot) =>
        [.. snapshot.Candidates.SelectMany(c => c.Files).Select(f => Path.GetRelativePath(_root.FullName, f.Path)).Order()];

    private static ScanRule Rule(string root, string pattern = "*", bool recurse = true) =>
        new("rule", Risk.Low, false, root, pattern, 0, recurse);

    [Fact]
    public void Wildcards_stand_for_folders_of_that_name_only()
    {
        Write(@"local\App\One\Cache\a");
        Write(@"local\App\Two\Cache\b");
        Write(@"local\App\Two\Data\keep");
        Write(@"local\App\Cache\keep");
        Write(@"local\Other\One\Cache\keep");

        Assert.Equal([@"local\App\One\Cache\a", @"local\App\Two\Cache\b"], Found(Scan(Rule(@"%LocalAppData%\App\*\Cache"))));
    }

    [Fact]
    public void Several_patterns_and_no_recursion_narrow_a_target()
    {
        Write(@"local\App\a.log");
        Write(@"local\App\b.tmp");
        Write(@"local\App\keep.db");
        Write(@"local\App\below\keep.log");

        Assert.Equal([@"local\App\a.log", @"local\App\b.tmp"], Found(Scan(Rule(@"%LocalAppData%\App", "*.log;*.tmp", false))));
    }

    [Fact]
    public void A_junction_that_matches_a_wildcard_is_not_entered()
    {
        Write(@"local\App\real\Cache\a");
        Write(@"elsewhere\Cache\keep");
        Junction(Path.Combine(_root.FullName, "local", "App", "linked"));

        var snapshot = Scan(Rule(@"%LocalAppData%\App\*\Cache"));

        Assert.Equal([@"local\App\real\Cache\a"], Found(snapshot));
        Assert.Contains(snapshot.Skipped, s => s.Reason == SkipReason.Link);
    }

    [Theory]
    [InlineData(@"%LocalAppData%\*\Cache")]
    [InlineData(@"%LocalAppData%\Ap?\Cache")]
    [InlineData(@"%LocalAppData%\App*\Cache")]
    [InlineData(@"%LocalAppData%\*Data\Cache")]
    [InlineData(@"%LocalAppData%\App\..\*")]
    public void The_first_folder_below_a_known_one_must_say_enough(string root) =>
        Assert.Null(Scanner().Expand(root));

    [Fact]
    public void A_wildcard_after_four_fixed_characters_is_allowed()
    {
        Write(@"local\Discord\a");
        Write(@"local\DiscordPTB\b");
        Write(@"local\Disco\keep");

        Assert.Equal([@"local\Discord\a", @"local\DiscordPTB\b"], Found(Scan(Rule(@"%LocalAppData%\Discord*"))));
    }

    [Fact]
    public void Names_that_start_with_a_dot_are_matched_like_any_other()
    {
        Write(@"local\App\.one\Cache\.hidden");

        Assert.Equal([@"local\App\.one\Cache\.hidden"], Found(Scan(Rule(@"%LocalAppData%\App\*\Cache"))));
    }

    [Fact]
    public void A_link_met_by_several_places_is_listed_once()
    {
        Write(@"elsewhere\keep");
        Directory.CreateDirectory(Path.Combine(_root.FullName, "local", "App"));
        Junction(Path.Combine(_root.FullName, "local", "App", "Data"));
        var rule = new ScanRule("two", Risk.Low, false,
            [new(@"%LocalAppData%\App\Data\*\Cache"), new(@"%LocalAppData%\App\Data\*\Logs")], 0);

        Assert.Single(Scan(rule).Skipped);
    }

    [Theory]
    [InlineData(@"local\App\One\Cache\a.log", true)]
    [InlineData(@"local\app\ONE\cache\sub\a.LOG", true)]
    [InlineData(@"local\App\One\Cache\a.db", false)]
    [InlineData(@"local\App\One\Data\a.log", false)]
    [InlineData(@"local\App\One\Cache", false)]
    [InlineData(@"local\Other\One\Cache\a.log", false)]
    [InlineData(@"roaming\App\One\Cache\a.log", false)]
    [InlineData(@"local\App\..\Cache\a.log", false)]
    [InlineData(@"local\App\One\Cache\..\..\a.log", false)]
    [InlineData(@"local\App\One\Cache\.. \a.log", false)]
    [InlineData(@"local\App\One\Cache/../a.log", false)]
    [InlineData(@"local\App\One\Cache\a.db:x.log", false)]
    public void A_rule_reaches_only_what_a_scan_would_list(string relative, bool reached) =>
        Assert.Equal(reached, OpenPCManager.Core.Scan.Scanner.Reaches(
            Rule(@"%LocalAppData%\App\*\Cache", "*.log"), Folder, _root.FullName + @"\" + relative));

    // Folders redirected to a server are read the same way; nothing is opened here.
    [Theory]
    [InlineData(@"\\server\share\me\App\One\Cache\a", true)]
    [InlineData(@"\\server\share\me\App\..\Cache\a", false)]
    [InlineData(@"\\server\share\me\App\One\Cache\..\a", false)]
    [InlineData(@"\\other\share\me\App\One\Cache\a", false)]
    public void A_known_folder_on_a_server_works_too(string file, bool reached) =>
        Assert.Equal(reached, OpenPCManager.Core.Scan.Scanner.Reaches(
            Rule(@"%AppData%\App\*\Cache"), _ => @"\\server\share\me", file));

    [Fact]
    public void A_stored_scan_that_points_outside_its_rule_is_not_used()
    {
        Write(@"local\App\a");
        var rule = Rule(@"%LocalAppData%\App");
        var store = Store();
        var snapshot = Scan(rule);
        var candidate = snapshot.Candidates[0];
        ScanSnapshot With(ScanCandidate changed) => snapshot with { Candidates = [changed] };
        ScanSnapshot? Stored(ScanSnapshot edited)
        {
            store.Save(edited);
            return store.LoadFor(edited.ScanId, "tester", [rule]);
        }

        Assert.NotNull(Stored(snapshot));

        // Another file under the same known folder.
        var elsewhere = Write(@"local\Documents\work.docx");
        Assert.Null(Stored(With(candidate with { Files = [.. candidate.Files, candidate.Files[0] with { Path = elsewhere }] })));

        // A made-up known folder that would hold the same file.
        Assert.Null(Stored(With(candidate with { Bases = [new("%LocalAppData%", _root.FullName)] })));
    }

    [Fact]
    public void A_stored_scan_with_duplicate_paths_bad_fields_or_future_time_is_not_used()
    {
        Write(@"local\App\a");
        var rule = Rule(@"%LocalAppData%\App");
        var store = Store();
        var snapshot = Scan(rule);
        var candidate = snapshot.Candidates[0];
        var file = candidate.Files[0];
        var scanFile = Path.Combine(_root.FullName, "scans", snapshot.ScanId.ToString("N") + ".json");
        ScanSnapshot? Stored(ScanSnapshot edited)
        {
            store.Save(edited);
            return store.LoadFor(edited.ScanId, "tester", [rule]);
        }

        Assert.NotNull(Stored(snapshot));

        // Same path listed twice with Links=2 would double-count and fake reclaimable space.
        var linked = file with { Facts = file.Facts with { Links = 2 } };
        Assert.Null(Stored(snapshot with { Candidates = [candidate with { Files = [linked, linked] }] }));

        // Negative link counts are invalid.
        Assert.Null(Stored(snapshot with { Candidates = [candidate with { Files = [file with { Facts = file.Facts with { Links = -1 } }] }] }));

        // Undefined status or skipped entries/reasons are rejected.
        store.Save(snapshot);
        var validJson = File.ReadAllText(scanFile);
        File.WriteAllText(scanFile, validJson.Replace("\"Status\":\"Complete\"", "\"Status\":99"));
        Assert.Null(store.Load(snapshot.ScanId));
        File.WriteAllText(scanFile, validJson.Replace("\"Skipped\":[]", "\"Skipped\":[null]"));
        Assert.Null(store.Load(snapshot.ScanId));
        File.WriteAllText(scanFile, validJson.Replace("\"Skipped\":[]", "\"Skipped\":[{\"Path\":\"x\",\"Reason\":99}]"));
        Assert.Null(store.Load(snapshot.ScanId));

        // Future timestamps beyond clock skew are rejected; small skew is tolerated.
        Assert.Null(Stored(snapshot with { StartedAt = DateTimeOffset.UtcNow.AddDays(1) }));
        Assert.NotNull(Stored(snapshot with { StartedAt = DateTimeOffset.UtcNow.AddMinutes(2) }));
    }

    [Fact]
    public void A_stored_scan_with_several_places_still_belongs_to_its_rules()
    {
        Write(@"local\App\a");
        Write(@"roaming\App\b");
        var rule = new ScanRule("two", Risk.Low, false, [new(@"%LocalAppData%\App"), new(@"%AppData%\App")], 0);
        var store = Store();
        var snapshot = Scan(rule);
        store.Save(snapshot);

        var loaded = store.LoadFor(snapshot.ScanId, "tester", [rule]);

        Assert.Equal(snapshot.ContentHash(), loaded!.ContentHash());
        Assert.Null(store.LoadFor(snapshot.ScanId, "tester", [rule with { Targets = [new(@"%LocalAppData%\App")] }]));
    }

    [Fact]
    public void Every_shipped_rule_loads_with_places_inside_the_users_folders()
    {
        var real = new Scanner(new FileReader(), FileReader.KnownFolder, TimeProvider.System);

        Assert.Equal(33, ScanRules.Default.Count);
        Assert.Equal(69, RuleCatalog.Choices.Count);
        Assert.Equal(102, RuleCatalog.All.Count);
        Assert.Equal(ScanRules.Default.Count + RuleCatalog.Choices.Count, RuleCatalog.All.Count);
        Assert.Equal(RuleCatalog.All.Count, RuleCatalog.All.Select(r => r.Id).Distinct().Count());
        Assert.All(RuleCatalog.All.SelectMany(r => r.Targets), t => Assert.NotNull(real.Expand(t.Root)));
    }

    // The reviewed file may drop entries and lines, never add or reword them.
    [Fact]
    public void The_reviewed_entries_are_unchanged_lines_of_the_pinned_source()
    {
        static Dictionary<string, HashSet<string>> Sections(string text)
        {
            var sections = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var current = "";
            foreach (var line in text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0 && l[0] != ';'))
            {
                if (line[0] == '[' && line[^1] == ']')
                {
                    sections[current = line] = [];
                }
                else if (current.Length > 0)
                {
                    sections[current].Add(line);
                }
            }

            return sections;
        }

        var source = Sections(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Winapp2.upstream.ini")));
        var reviewed = Sections(RuleCatalog.ReviewedText());

        Assert.Equal(RuleCatalog.Choices.Count, reviewed.Count);
        Assert.All(reviewed, section =>
        {
            Assert.True(source.ContainsKey(section.Key), section.Key);
            Assert.Subset(source[section.Key], section.Value);
        });
    }

    [Theory]
    [InlineData(@"RegKey1=HKCU\Software\App")]
    [InlineData(@"ExcludeKey1=REG|HKCU\Software\App")]
    [InlineData(@"ExcludeKey1=FILE|%ProgramFiles%\App\|keep.db")]
    [InlineData(@"ExcludeKey1=PATH|%LocalAppData%\App\..\x\|*")]
    [InlineData(@"ExcludeKey1=FILE|%LocalAppData%\*|keep.db")]
    [InlineData(@"ExcludeKey1=FILE|%LocalAppData%\App\|keep\db")]
    [InlineData(@"ExcludeKey1=FILE|%LocalAppData%\App|")]
    [InlineData("SpecialDetect=DET_CHROME")]
    [InlineData("DetectOS=10.0|")]
    [InlineData("SomethingNew=1")]
    [InlineData("a line without a key")]
    [InlineData(@"FileKey2=%ProgramFiles%\App|*.log")]
    [InlineData(@"FileKey2=%LocalAppData%|*.log")]
    [InlineData(@"FileKey2=%LocalAppData%\*|*.log")]
    [InlineData(@"FileKey2=%LocalAppData%\App\..\..|*")]
    [InlineData(@"FileKey2=%LocalAppData%\App\%Other%|*")]
    [InlineData(@"FileKey2=C:\Windows|*")]
    [InlineData(@"FileKey2=%LocalAppData%\App|*|DELETEALL")]
    [InlineData(@"FileKey2=%LocalAppData%\App|RECURSE")]
    [InlineData(@"FileKey2=%LocalAppData%\App|..\*.db")]
    [InlineData(@"FileKey2=%LocalAppData%\App")]
    public void One_line_that_is_not_understood_drops_the_whole_entry(string line)
    {
        const string Good = "[App *]\nDetectFile=%LocalAppData%\\App\nFileKey1=%LocalAppData%\\App\\Cache|*.*|RECURSE\n";
        var choice = new Winapp2Choice("App", "app", Risk.Low, false);

        Assert.Single(Winapp2Rules.Read(Good, [choice]));
        Assert.Empty(Winapp2Rules.Read(Good + line + "\n", [choice]));
    }

    [Fact]
    public void An_entry_given_twice_is_not_used_and_all_files_means_all_files()
    {
        const string Entry = "[App]\nDetectFile=%LocalAppData%\\App\nFileKey1=%LocalAppData%\\App|*.*\n";
        var choice = new Winapp2Choice("App", "app", Risk.Low, false);

        Assert.Empty(Winapp2Rules.Read(Entry + Entry, [choice]));
        Assert.Equal(new ScanTarget(@"%LocalAppData%\App", "*", false), Assert.Single(Winapp2Rules.Read(Entry, [choice])).Targets[0]);
    }

    [Fact]
    public void Exclude_keys_keep_matching_files_and_folders_out_of_scan_and_reaches()
    {
        const string Ini =
            "[App *]\n" +
            "DetectFile=%LocalAppData%\\App\n" +
            "FileKey1=%LocalAppData%\\App|*|REMOVESELF\n" +
            "ExcludeKey1=FILE|%LocalAppData%\\App\\|keep.db\n" +
            "ExcludeKey2=PATH|%LocalAppData%\\App\\Storage\\*\\|*.*\n";
        var rule = Assert.Single(Winapp2Rules.Read(Ini, [new("App", "app", Risk.Low, false)]));
        Assert.Equal(2, rule.Excludes!.Count);
        Assert.Equal(new ScanExclude(@"%LocalAppData%\App", "keep.db", false), rule.Excludes[0]);
        Assert.Equal(new ScanExclude(@"%LocalAppData%\App\Storage\*", "*", true), rule.Excludes[1]);

        var drop = Write(@"local\App\drop.bin");
        var keep = Write(@"local\App\keep.db");
        var subKeep = Write(@"local\App\sub\keep.db");
        var storage = Write(@"local\App\Storage\offline\track.dat");
        var storageDirect = Write(@"local\App\Storage\index.dat");

        Assert.Equal(
            [
                @"local\App\drop.bin",
                @"local\App\Storage\index.dat",
                @"local\App\sub\keep.db",
            ],
            Found(Scan(rule)));

        Assert.True(OpenPCManager.Core.Scan.Scanner.Reaches(rule, Folder, drop));
        Assert.False(OpenPCManager.Core.Scan.Scanner.Reaches(rule, Folder, keep));
        Assert.True(OpenPCManager.Core.Scan.Scanner.Reaches(rule, Folder, subKeep));
        Assert.False(OpenPCManager.Core.Scan.Scanner.Reaches(rule, Folder, storage));
        Assert.True(OpenPCManager.Core.Scan.Scanner.Reaches(rule, Folder, storageDirect));
    }

    [Fact]
    public void Shipped_spotify_and_obs_rules_enforce_their_upstream_excludes()
    {
        var spotify = RuleCatalog.All.Single(r => r.Id == "app.spotify.cache");
        var obs = RuleCatalog.All.Single(r => r.Id == "app.obs.cache");
        Assert.Equal(Risk.Review, spotify.Risk);
        Assert.Equal(Risk.Review, obs.Risk);

        var spotifyCache = Write(@"local\Spotify\Data\aa\cachefile");
        var spotifyOffline = Write(@"local\Spotify\Storage\01\song.enc");
        var obsCache = Write(@"roaming\obs-studio\plugin_config\obs-browser\Cache\a");
        var obsPrefs = Write(@"roaming\obs-studio\plugin_config\obs-browser\LocalPrefs.json");

        Assert.Equal([@"local\Spotify\Data\aa\cachefile"], Found(Scan(spotify)));
        Assert.False(OpenPCManager.Core.Scan.Scanner.Reaches(spotify, Folder, spotifyOffline));
        Assert.True(OpenPCManager.Core.Scan.Scanner.Reaches(spotify, Folder, spotifyCache));

        Assert.Equal([@"roaming\obs-studio\plugin_config\obs-browser\Cache\a"], Found(Scan(obs)));
        Assert.False(OpenPCManager.Core.Scan.Scanner.Reaches(obs, Folder, obsPrefs));
        Assert.True(OpenPCManager.Core.Scan.Scanner.Reaches(obs, Folder, obsCache));
    }

    // What people would miss. No shipped rule may ever list any of it.
    [Fact]
    public void No_rule_reaches_chats_sign_ins_bookmarks_or_work()
    {
        string[] precious =
        [
            @"profile\Documents\Tencent Files\10001\Msg3.0.db",
            @"profile\Documents\WeChat Files\wxid\Msg\ChatMsg.db",
            @"profile\Documents\project\main.cs",
            @"roaming\Tencent\WeChat\All Users\config\config.data",
            @"roaming\Tencent\WXWork\Data\1\Cache\File\2026-12\report.docx",
            @"roaming\QQ\nt_qq\global\nt_data\msg.db",
            @"roaming\DingTalk\globalStorage\chat.db",
            @"roaming\LarkShell\sdk_storage\db\messages.db",
            @"roaming\Code\User\settings.json",
            @"roaming\Code\User\History\a\entry.ts",
            @"roaming\Code\Local Storage\leveldb\000003.log",
            @"roaming\Code\Cookies",
            @"roaming\Code\Backups\workspace\untitled",
            @"roaming\Cursor\User\settings.json",
            @"roaming\Windsurf\User\settings.json",
            @"roaming\discord\Local Storage\leveldb\000003.log",
            @"roaming\discord\Network\Cookies",
            @"roaming\Slack\storage\root-state.json",
            @"roaming\Slack\Cookies",
            @"roaming\Mozilla\Firefox\Profiles\x.default\logins.json",
            @"roaming\Mozilla\Firefox\Profiles\x.default\places.sqlite",
            @"local\Mozilla\Firefox\Profiles\x.default\keep.txt",
            @"local\Microsoft\Edge\User Data\Default\Login Data",
            @"local\Microsoft\Edge\User Data\Default\Bookmarks",
            @"local\Microsoft\Edge\User Data\Default\Local Storage\leveldb\000003.log",
            @"local\Microsoft\Edge\User Data\Default\Service Worker\CacheStorage\a",
            @"local\Google\Chrome\User Data\Profile 1\History",
            @"local\Google\Chrome\User Data\Profile 1\IndexedDB\a",
            @"local\BraveSoftware\Brave-Browser\User Data\Default\Login Data",
            @"local\Vivaldi\User Data\Default\Bookmarks",
            @"roaming\Opera Software\Opera Stable\Default\Cookies",
            @"roaming\Opera Software\Opera GX Stable\Default\History",
            @"local\Packages\TheBrowserCompany.Arc_ttt1ap7aakyb4\LocalCache\Local\Arc\User Data\Default\Login Data",
            @"roaming\librewolf\Profiles\x.default\places.sqlite",
            @"local\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\Cookies",
            @"local\Spotify\Storage\00\offline.bnk",
            @"roaming\Spotify\prefs",
            @"roaming\obs-studio\plugin_config\obs-browser\LocalPrefs.json",
            @"roaming\obs-studio\basic\scenes\Untitled.json",
            @"roaming\Kingsoft\office6\backup\draft.docx",
            @"roaming\Kingsoft\office6\draft.bak",
            @"roaming\Notion\notion.db",
            @"roaming\Zoom\data\zoommeeting.db",
            @"roaming\vlc\ml.xspf",
            @"profile\.gimp-2.10\brushes\mine.gbr",
            @"profile\source\repos\MyApp\MyApp.sln",
            @"profile\.AndroidStudio2.3\config\options\other.xml",
            @"local\uv\config\uv.toml",
            @"roaming\pypoetry\config.toml",
            @"roaming\Docker Desktop\settings-store.json",
            @"roaming\Postman\partitions\postman_user_cookies\Network\Cookies",
            @"profile\.cargo\bin\tool.exe",
            @"profile\.gradle\gradle.properties",
            @"profile\.nuget\NuGet\NuGet.Config",
            @"profile\.m2\repository\mine\lib.jar",
            @"roaming\obsidian\Local Storage\leveldb\000003.log",
            @"roaming\obsidian\obsidian.json",
            @"roaming\Figma\settings.json",
            @"profile\scoop\apps\git\current\git.exe",
            @"local\Microsoft\PowerToys\settings.json",
            @"roaming\Thunderbird\Profiles\x.default\logins.json",
            @"roaming\Thunderbird\Profiles\x.default\Mail\Local Folders\Inbox",
            @"roaming\LibreOffice\4\User\backup\important.odt",
            @"local\qBittorrent\BT_backup\abc.torrent",
            @"roaming\Daum\PotPlayer\History\recent.txt",
            @"local\krita\brushes\mine.kpp",
            @"roaming\Audacity\audacity.cfg",
            @"local\Adobe\AcroCef\DC\Acrobat\Cookie\Cookies",
            @"roaming\Adobe\Acrobat\6.0\Collab\OfflineDocs\doc.pdf",
        ];
        // One file for each kind of place, to show the rules do work on this made-up folder.
        string[] caches =
        [
            @"local\Microsoft\Edge\User Data\Profile 2\Code Cache\js\a",
            @"local\Mozilla\Firefox\Profiles\x.default\cache2\entries\a",
            @"local\BraveSoftware\Brave-Browser\User Data\Default\Cache\a",
            @"roaming\Opera Software\Opera Stable\Default\Cache\a",
            @"roaming\Code\CachedData\a",
            @"roaming\Windsurf\CachedData\a",
            @"roaming\discord\Cache\a",
            @"roaming\Tencent\WeChat\Log\a.log",
            @"roaming\QQ\Logs\a.log",
            @"local\D3DSCache\a",
            @"profile\AppData\LocalLow\NVIDIA\DXCache\a",
            @"profile\AppData\LocalLow\AMD\DxCache\a",
            @"profile\AppData\LocalLow\Intel\ShaderCache\a",
            @"local\Steam\htmlcache\a",
            @"local\uv\cache\a",
            @"local\pnpm\store\a",
            @"local\Pub\Cache\a",
            @"local\Spotify\Data\aa\cachefile",
            @"roaming\obs-studio\logs\a.txt",
            @"roaming\Kingsoft\office6\OfficeSpace\log\a.log",
            @"roaming\obsidian\Cache\a",
            @"roaming\Figma\GPUCache\a",
            @"profile\scoop\cache\git#2.47#a.7z",
            @"local\ruff\cache\a",
            @"local\pipx\Logs\a.log",
            @"local\turbo\cache\a",
            @"local\Microsoft\PowerToys\FancyZonesLogs\a.log",
            @"roaming\Thunderbird\Profiles\x.default\shader-cache\a",
            @"roaming\HandBrake\logs\a.log",
            @"local\Audacity\CrashReports\a.dmp",
            @"roaming\LibreOffice\4\User\temp\a.tmp",
            @"local\qBittorrent\cache\a",
            @"roaming\Daum\PotPlayer\Log\a.log",
            @"local\krita\cache\a",
            @"local\Adobe\Acrobat\DC\thumbcache\reader\files\a",
            @"roaming\Adobe\Adobe Media Encoder\25.0\logs\a.log",
        ];
        foreach (var file in precious.Concat(caches))
        {
            Write(file);
        }

        var found = Found(Scan([.. RuleCatalog.All]));

        Assert.Equal(caches.Order(), found);
    }
}
