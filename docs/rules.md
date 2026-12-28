# 清理规则与审核记录

最后更新：2026-12-28。当前共 80 条：23 条自写，57 条来自 Winapp2。规则版本 `5`。

## 原则

- 只开放缓存和日志。聊天记录、登录状态、书签、历史、设置、扩展、源代码和收到的文件一律不碰。
- 只扫描当前用户的 `%LocalAppData%`、`%AppData%`、`%UserProfile%` 下面的目录。紧跟其后的第一层目录名要么不带通配符，要么通配符前至少有 4 个固定字符。
- “低风险”默认勾选；“需确认”不默认勾选。风险和是否需要重新下载由本项目判断，不采用规则文件里的 `Default`。
- 支持 `ExcludeKey` 的 `FILE` 与 `PATH` 排除规则（在 `Scanner.Scan` 与 `Scanner.Reaches` 双层生效），并同样校验目录和通配符安全；出现 `REG`、其他变量或读不懂的行仍整条停用。
- 按读规则文件和已知的目录结构判断。**各软件的实际目录内容没有逐一在装有该软件的电脑上核对。**

## Winapp2 条目

来源见 [第三方声明](../THIRD-PARTY-NOTICES.md)。

条目里的 `Detect` / `DetectFile`（软件是否安装）**不使用**：每条规则在每台电脑上都扫，目录不存在就没有结果。安装检测只可能让缓存漏掉（检测项读取失败时按“未安装”处理；一个条目的几个目录也可能不是同时存在）。卸载软件后留下的缓存会照常列出。因此审核新条目时，目录本身必须能确定属于该软件。

| 条目 | 风险 | 取了哪些 | 没取的和原因 |
|---|---|---|---|
| Microsoft DirectX Shader Cache | 低 | 用户目录的着色器缓存 | 系统账户目录：不在当前用户范围 |
| NVIDIA Shader Cache | 低 | `%LocalAppData%\NVIDIA\*Cache`、LocalLow 下两处 | 系统目录和应用包目录 |
| Mozilla Firefox Caches | 低 | `%LocalAppData%` 配置目录下的 `*cache*` | 漫游目录里的状态文件、临时存储；商店版 |
| Discord | 低 | `*Cache`、`Logs` | 按类型删除的数据库日志和配额文件、模块数据、安装包 |
| Slack | 低 | `*Cache`、`logs` | Service Worker 缓存（网页离线数据） |
| Microsoft Teams (new) | 需确认 | `*Cache`、`Logs` | Service Worker 缓存、崩溃报告 |
| Tencent WeChat | 低 | 两处日志目录 | `bak` 目录：内容不明；浏览组件日志 |
| Tencent WeChat Work | 低 | 日志目录 | 缓存图片和截图：可能是用户要的文件 |
| Microsoft VS Code | 需确认 | 各类 `Cache` 目录 | **`cookies*`、`Local Storage`**（登录状态和扩展数据）、`blob_storage` |
| Cursor Cache | 需确认 | 全部 | |
| JetBrains IDE Logs | 低 | 全部 | |
| pip / Yarn / pnpm / Cargo / Electron / Bun / Deno | 需确认，需联网 | 全部 | |
| Go Build Cache | 需确认，可离线 | 全部 | |
| Vivaldi / Brave / Opera / Opera GX / Arc / LibreWolf Caches | 低 | `*Cache*`、`Shared Dictionary\cache`、`shader-cache` | LevelDB、数据库日志、Service Worker、blob_storage、头像与通知状态 |
| AMD | 低 | `%LocalAppData%\AMD\*Cache`、`qmlcache`、`vkcache`、`cn\*.log`、`LocalLow\AMD\DxCache` | QtWebEngine 网络状态/历史、系统目录、`%LocalAppData%\Setup`（通用名）及安装包 |
| Intel Shader Cache | 低 | `LocalLow\Intel\ShaderCache` | 系统账户与 `ProgramData` 目录 |
| Steam | 低 | `SteamVR\Logs`、`%LocalAppData%\Steam\htmlcache` | `ProgramFiles` 下 Steam 本体、日志与 `userdata` |
| Epic Games Launcher | 低 | 日志、崩溃报告、`BrowserCache`/`WebCache*` | `ProgramData` 服务日志 |
| Battle.net | 低 | `*Cache`、`BrowserCaches\common`、错误与日志 | `CachedData.db`、遥测、`ProgramData` |
| EA App | 低 | `*Cache`、`qmlcache`、`Logs`、`Web Cache` | QtWebEngine 状态/配额、`OfflineTelemetry`、系统目录 |
| Riot Client | 低 | 崩溃报告、`Logs` | `riot-client-ux`、Cookies |
| Docker Desktop Cache | 需确认 | 全部 | |
| Docker Desktop Logs | 低 | 全部 | |
| Flutter Pub Cache / Composer | 需确认，需联网 | `Pub\Cache`、`Composer\{files,repo,vcs}` | Composer `*-old.phar` |
| GitHub Desktop | 低 | 全部 | |
| Microsoft Visual Studio | 需确认 | `ComponentModelCache`、`MEFCacheBackup`、`ProjectAssemblies`、`TextMateCache`、`SettingsLogs`、WebView2 崩溃报告、`websiteCache` | 扩展缓存、系统账户与 `ProgramFiles` |
| Postman | 低 | `*Cache`、日志、`GPUCache`、`webrtc_event_logs` | `postman_user_cookies` 分区 |
| Android Studio | 低 | `.AndroidStudio2.3\system\{log,tmp}` | `.gradle\*.log` |
| Spotify | 需确认 | `%AppData%\Spotify\*.log`、`%LocalAppData%\Spotify`（含 `ExcludeKey1=PATH\|%LocalAppData%\Spotify\Storage\*\|*`） | `users\*`、商店版；因 `FileKey9` 范围较宽，标记为需确认且默认不勾选 |
| OBS Studio | 需确认 | 崩溃转储、日志、`profiler_data`、`obs-browser`（含 `ExcludeKey1=FILE\|%AppData%\obs-studio\plugin_config\obs-browser\|LocalPrefs.json`） | `node-server`、`ProgramData`；因 `obs-browser` 可能含浏览器源登录态，标记为需确认且默认不勾选 |
| Notion | 需确认 | `*Cache`、`logs`、`notion-updater` | `DIPS*` |
| GIMP | 低 | `CrashLog`、`tmp` | `recently-used.xbel`、`webkit`、`documents`、缩略图 |
| Kingsoft Office (WPS) | 低 | 安装/更新/OfficeSpace 日志、`cache\http*`、`WebCache\http*` | `*.bak`、`backup`、`ProgramFiles` |
| VLC Media Player | 低 | `crashdump*` | 媒体库/播放列表临时文件、封面、商店版与 `ProgramFiles` |
| Zoom | 低 | `Logs`、`Reports` | `data` 数据库/下载、WebviewCache 状态、安装包 |

v0.2 M1 同时新增 9 条自写规则（均为纯缓存/日志目录）：`dev.uv.cache`、`dev.poetry.cache`、`dev.windsurf.cache`、`dev.zed.logs`、`app.qqnt.logs`、`app.dingtalk.logs`、`app.feishu.logs`、`app.bilibili.cache`、`app.neteasemusic.cache`。

### v0.4 M3 新增规则（16 条：6 条自写 + 10 条 Winapp2，均低风险或明确标注需联网）

**自写规则（6 条）**：`app.obsidian.cache`（仅 `Cache`/`Code Cache`/`GPUCache`，绝不碰笔记库）、`app.figma.cache`（仅 `Cache`/`Code Cache`/`GPUCache`）、`dev.scoop.cache`（需确认、需联网，仅 `scoop\cache`）、`dev.ruff.cache`、`dev.pipx.logs`、`dev.turbo.cache`。

| 条目 | 风险 | 取了哪些 | 没取的和原因 |
|---|---|---|---|
| Microsoft PowerToys | 低 | `%LocalAppData%\Microsoft\PowerToys\*Logs\*.log`、`etw\PowerToys-*.etl` | 商店包配置与 `TempState` |
| Thunderbird Caches | 低 | `shader-cache`、商店版 `*cache*` 与 `shader-cache` | 邮件目录、登录态、通知数据库、`.corrupt` 邮件修复文件 |
| HandBrake | 低 | `HandBrake\*\*.tmp`、`logs` | `%ProgramFiles%` 崩溃转储 |
| Audacity | 低 | `lastlog.txt`、`CrashReports` | `RegKey1` |
| LibreOffice | 低 | `cache\*.log`、`crash`、`extensions\shared\log.*`、`User\temp`、`uno_packages\cache\log.*` | **`User\backup`（文档备份）** 与 `%ProgramFiles%` |
| qBittorrent | 低 | `cache`、`logs` | `BT_backup` 种子备份与下载目录 |
| PotPlayer | 低 | `%AppData%`/`%LocalAppData%\Daum\PotPlayer\Log` | **`History`（播放历史）** 与 `RegKey1/2` |
| Krita | 低 | `%LocalAppData%\krita\cache` | 根目录 `%LocalAppData%\krita*.log` |
| Adobe Acrobat Reader | 低 | `CRLCache`、`Cache\*.lst`、`thumbcache\reader\files`、`ToolsSearchCacheRdr`、`AcroCef\DC\Acrobat\Cache` | **`Cookie`、`OfflineDocs`、`Reviews`、`MRUFormsList`**、`CommonProgramFiles`、`ARM` |
| Adobe Creative Cloud | 低 | 各组件 `logs` / `Log` / `clientLogs` | `com.adobe.dunamis`、`CommonProgramFiles`、`ProgramData`、`ProgramFiles` |

### v0.5 M1 新增（共 22 条：10 条自写 + 12 条 Winapp2，总计 102 条）

**自写规则（10 条）**：`dev.cursor.logs`（仅 `%AppData%\Cursor\logs`）、`dev.vcpkg.archives`（需确认、需联网，仅 `vcpkg\archives`）、`dev.sccache.cache`、`dev.ccache.cache`、`dev.winget.logs`（仅 `DiagOutputDir\*.log`）、`dev.jetbrains.caches`（需确认，仅 `JetBrains\*\caches`）、`app.typora.cache`（仅 `Cache`/`Code Cache`/`GPUCache`）、`app.insomnia.cache`（仅 `Cache`/`Code Cache`/`GPUCache`）、`app.element.cache`（仅 `Cache`/`Code Cache`/`GPUCache`）、`app.windows.wer.user`（仅当前用户 `WER\ReportArchive` 与 `ReportQueue`）。

| 条目 | 风险 | 取了哪些 | 没取的和原因 |
|---|---|---|---|
| Notepad++ | 低 | `*.log`、`plugin_install_temp` | 未保存文件备份与会话 |
| SumatraPDF | 低 | `%AppData%`/`%LocalAppData%` 下 `sumatrapdfcache` | `FileKey3`（PortableApps 路径） |
| mpv | 低 | `%LocalAppData%\mpv\cache` | — |
| Calibre | 低 | `calibre-cache`、两处 `GPUCache` | `Visited Links`、`Session Storage`、`blob_storage`、`Platform Notifications` |
| Plex | 低 | `cache`、`logs`、`Plex Media Server\Cache` & `logs`、`GPUCache` | `FileKey5`（`Visited Links`） |
| Kodi | 低 | `Cache`、`UserData\Cache`、`Thumbnails` | `FileKey1`（含 `*.txt`）、`FileKey2`（`Addons\Packages`） |
| Stremio | 低 | `Stremio-Cache`、`Cache`、`Service Worker\*Cache*` | `FileKey3`（`Visited Links`、`Origin Bound Certs`、`QuotaManager`） |
| Corsair iCue | 低 | `%LocalAppData%\Corsair\CUE\logs\*.log` | `%ProgramData%` 系统日志 |
| Nextcloud | 低 | `Logs`、`Cache\qmlcache` | `FileKey1`（含 `*.msi` 与配置备份 `nextcloud.cfg.backup_*`） |
| TIDAL | 低 | `*Cache`、`CrashDumps`、`Crashpad`、`Logs`、`*.log` | — |
| Waterfox Caches | 低 | `shader-cache`、`storage\temporary`、`**cache*`、`thumbnails` | `.corrupt`、安全/权限/通知存储、`chrome_debugger_profile` |
| Zen Caches | 低 | `shader-cache`、`storage\temporary`、`**cache*`、`thumbnails` | `.corrupt`、安全/权限/通知存储、`chrome_debugger_profile` |

## 看过但不开放

| 条目 | 原因 |
|---|---|
| **Tencent QQ** | 会删除整个 `Documents\Tencent Files`，即全部聊天记录和收到的文件；上游默认勾选 |
| Google Chrome / Microsoft Edge 各条目 | 含按类型删除 LevelDB、数据库日志等行；本项目用自写规则，只取各配置的 `Cache`、`Code Cache`、`GPUCache` |
| Maven Repository | 仓库里可能有只在本机安装过、无法重新下载的产物 |
| Playwright Browsers、Cypress | 删掉后工具不能用，要手动重装，不算垃圾 |
| JetBrains IDE Caches | 是否连带本地历史没有确认 |
| Telegram | 混有数据库日志、下载目录或离线内容，以后再审 |

## 增加一条规则

1. 在子模块的 `Winapp2.ini` 里找到条目，逐行确认删掉会失去什么。
2. 把条目复制到 `src/OpenPCManager.Windows/Rules/winapp2-reviewed.ini`，只能整行删减，不能改写；删了哪些在条目上方注明。
3. 在 `RuleCatalog.Choices` 里登记编号和风险，在中英文资源里加 `Item_` 和 `Impact_`。
4. 在 `RuleTests` 的“不可触碰”清单里加上该软件的用户数据样例。
5. 在本页记录结论。

## 更新子模块

固定的提交只在读过差异后更新：查看 `FluentCleaner.Core` 那 5 个文件和 `Winapp2.ini` 中已开放条目的变化，再跑测试（它会指出审核文件里与新版本不一致的行）。
