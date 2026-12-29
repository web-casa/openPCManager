# 进度

**当前状态（2026-12-29）：** **`v0.7.0` 全批次（问题诊断向导、开发者环境中心、WinGet 增强、全局任务中心、开机耗时历史趋势、应用空间占用关联）及 9 套完整主题风格（含外部包修复 `88368a8`）均已完成本地开发与验证（仅本地提交，未推送、未打标签）。**

## v0.7.0 Batch 2：开机耗时历史趋势 & 应用空间占用关联（2026-12-29，经 Codex 独立方案审查）

- **方案前置审查**：通过只读 `codex-review` 对两项功能初版设计进行对抗性审查（0 P0 / 9 P1 / 6 P2 / 3 P3），全部核心修正均已落地后再进入实现。
- **开机耗时历史趋势（`Page.Startup` 第 2 标签 `BootTrend`）**：新增 `BootTimeModels`、`BootEventCorrelator`、`BootHistoryStore`（跨进程互斥锁 + `SchemaVersion=1` + 仅存匿名时长/类型，不存慢应用名或 SID）、`BootHistorySession`（单调 `RunId` 防过期覆盖）、`BootTimeReader`（Event 100/101 分离查询 + 标准用户 `System 12/27/6005` & `Winlogon 812` 当前用户 SID 回退，严禁混算不同口径或启动类型）与 `Sparkline.FitToCount` / `SegmentedBar` 可视化。
- **应用空间占用关联（`Page.Space` 第 6 标签 `AppStorage`）**：保持现有卸载 `ProtectedFolderSet.CreateDefault()` 零改动；新增独立只读 `AppStoragePathPolicy`、`AppStorageCatalog`（无损枚举 + Win32 `PackageFamilyNameFromFullName` 解析）、`AppStorageCorrelator`（Store 按 PFN 去重、Chromium/Electron 多 Profile 纯缓存严格白名单、父子目录/LocalAppData\\Programs 零重叠）、`BoundedStorageScanner`（全局 `FileIdentity` 硬链接去重、估算与实测严格分列、全局预算截断返回 `Partial`）、`AppStorageSession` 与 `TaskCenter` 进度/取消联动。
- **诊断与外部主题包修复**：`DiagnosticsViewModel` 如实区分 `NotScanned / AccessDenied / Partial` 避免误报健康，导出保持纯聚合脱敏；`88368a8` 补齐 `SkyScene` 外部包 `day/night` 回退、`FadePicture` 外部包加载与字符串 URI 向导图修复及切主题清缓存。

## 主题风格：8 套新主题（2026-12-29，负责人确认全部保留）

- 保留原“晴空蔚蓝”，新增 `clay`、`flat`、`ink`、`pixel`、`neon`、`aurora`、`botanical`、`riso`，取代此前 3 套只有配色的占位主题。一套主题现在决定配色、主视觉、图标（图片或系统字形）、圆角边框、标题字体和首屏文字颜色，主视觉不必随天气变化。见[主题指南](theming-guide.md)。
- **素材未补齐（图片接口限流与 503）**：除晴空和纯色极简外，7 套深色主视觉是浅色图压暗的临时版；除植物手札外的 6 套，12 枚次要图标仍是默认样式。接口恢复后运行 `tools/generate-theme-art.mjs` 与 `tools/pack-theme-art.py`（不带 `--interim`）即可替换。
- 检查：Release 构建 0 警告 / 0 错误，1,159 项单元测试通过（含主题素材齐全与文字对比度 ≥ 4.5:1），9 套主题离屏截图目检。**未做**：弹窗交互（`ui-smoke.ps1`）、高对比度实机切换。

## v0.7.0 开发与本地验证（2026-12-29，未推送 / 未打标签）

- **电脑问题诊断向导与脱敏报告导出（`640bdbf`，`Page.Diagnostics`，「更多」卡片 7）**：覆盖 7 大常见故障场景（开机慢 / C 盘满 / 断网 / 软件打不开 / 文件删不掉 / 异常卡顿 / 续航下降），支持 HTML / Markdown / JSON 三格式脱敏导出（自动抹除用户名与用户目录路径）。
- **开发者环境与构建缓存诊断中心（`640bdbf`，`Page.DevEnv`，「更多」卡片 8，凑齐 2×4 对称网格）**：严格只读探测 10 种常用工具链（`.NET / Node / npm / pnpm / Python / Java / Go / Cargo / Git / Docker`）、WSL / Docker `.vhdx` 虚拟磁盘体积与 11 类可重建构建缓存目录。
- **WinGet 更新中心完善 & 全局任务中心（本地提交）**：新增 `WinGetIgnoreStore`（忽略指定版本与一键恢复）、更新项「正在运行」提示徽章、已安装软件清单导出（Markdown / CSV / JSON），以及经典/简约外壳底部轻量化全局任务中心状态胶囊与弹窗（实时显示扫描进度、取消与近期记录）。

## v0.6.0 扩展交付（2026-12-29，未推送 / 未打标签）

- **中文换行与孤字走查修复（`9f3e769`）**：21 张 `1280×820` / `960×620` 截图走查，修复 9 类孤字/断词/悬挂 `·`/品牌名前后多余空格并放宽居中空态容器。
- **多套主题风格框架（`d3fda31`，交接 Claude Code）**：新增 `ThemeStyleRegistry`（4 套内置主题：`sky-blue`、`emerald-forest`、`sunset-amber`、`midnight-violet` + 外部 JSON 包安全加载）、`Palette` / `SkyScene` 动态换肤与渐变兜底、设置页色卡选择器与 [theming-guide.md](theming-guide.md)。
- **设计稿 `#9` 桌面右下角小面板与可关闭悬浮条（`022c6bc`）**：`TrayFlyoutWindow` 升级为 3×2 快捷操作 + 带进度条实时仪表 + 白色「体检」胶囊 + 悬浮条开关；`DesktopMonitorWindow` 重做为 272×52 圆角悬浮条，带内联 `×` 关闭与右键菜单。
- **「更多」页开源鸣谢、WebCasa 与 `openpcmanager.com`（`914f01b`）**：新增严格 HTTPS 白名单外链跳转、8 项核心依赖鸣谢与 8 项设计灵感致谢，并在设置页底部横幅、`README.md`、`THIRD-PARTY-NOTICES.md`、`WinGet` 模板与 `installer.iss` 补充 `openpcmanager.com` / `web.casa`。
- **Microsoft Store MSIX 打包基建（本地提交）**：新增 `RuntimeEnvironmentDetector.IsPackagedMsix()`（商店包自动禁 Helper 与外部更新器以符合 Policy 10.2.3）、`packaging/msix/Package.appxmanifest.template`（`53660AlanM.openpcmanager` / `CN=84AC3716-04E0-4D67-8951-0D3E51674CA0` / `AlanM.` / Store ID `9N115CJ0V05T`）、6 张 `#03` 视觉资源 PNG、`tools/package-msix.ps1` 与 [packaging/msix/README.md](../packaging/msix/README.md)。

## v0.6.0 开发与本地验证（2026-12-29，未推送 / 未打标签）

- **产品图标 `#03`、版本升级与 ViewModel 拆分（`f67fb9d`）**：
  - 将选定的 `#03` 候选图转换为 7 帧多分辨率 `src/OpenPCManager.App/Assets/AppIcon.ico`（16/24/32/48/64/128/256 px，`111,102` 字节）。
  - 跳过 `v0.5.1` 打包，版本直接升至 `0.6.0`（`Directory.Build.props`、`PcctlMcpServer`、`tools/publish.ps1`、`packaging/winget/*.yaml`、`tools/installer.iss`、`MainViewModel` 配置导出）。
  - 拆分 `ListPages.cs` 为 5 个独立文件，拆分 `OverlayViewModel.cs` 为 4 个 `partial` 文件，提升可维护性。
- **M1 统一恢复中心与品牌命名（`fde8b84`）**：
  - 新增 `src/OpenPCManager.Core/Recovery/RecoveryModels.cs` 并在 `HistoryViewModel` / `MainViewModel` / `PagesView.xaml` 聚合隔离区、用户/系统 PATH 备份、Hosts 快照、代理备份、残留备份、右键菜单备份与操作日志；提供 KPI 概览与 4 类筛选标签（`全部` / `隔离区` / `系统备份` / `清理日志`）。
  - 按负责人要求统一面向用户的展示品牌名：**英文/德文 `OpenPCManager`**、**简体中文 `开放电脑管家`**、**繁體中文 `開放電腦管家`**（覆盖四语 `.resx`、规则包筛选、`WinGet` 清单显示名、`installer.iss` `AppName` 与 `README.md`），同时保留 `%LocalAppData%\openPCManager`、`%ProgramData%\openPCManager`、`openPCManager.exe`、`<Product>openPCManager</Product>`、`UserAgent` 与 `WebCasa.openPCManager` 包标识以保障数据目录与现有测试兼容性。
- **M2 磁盘空间变化追踪（`2fc0144`）**：
  - 新增 `src/OpenPCManager.Core/Space/SpaceChangeTracker.cs`（`SpaceSnapshotStore` 限制最多 30 份快照与 5 MB 总上限，含重解析点防护与写后读回验真；`SpaceDiffAnalyzer` 计算增长/减少排行）。
  - 在 `SpaceViewModel` 与 `SpaceView.xaml` 新增第 5 个标签 **`变化追踪`**（`SpaceTab.History`），真实扫描完成自动记录快照，支持基线选择、KPI 概览、增长/减少目录列表与定位目录（`--scan-root` 测试模式不写入真实快照文件）。
- **M3 清理规则通俗解释与一键排除（本地提交）**：
  - 新增 `src/OpenPCManager.Core/Scan/RuleExplanationCatalog.cs`，按规则族提供“为什么可以清理 / 如实恢复方式 / 绝不会影响清单”（`Quarantine` 标示 30 天可恢复，`Delete` 绝不误标为可恢复）。
  - 在 `WorkbenchViewModel` / `WorkbenchView.xaml` 右侧详情栏新增解释卡片、绿色勾选保护清单与 **`加入排除列表`** 按钮（真实模式持久化至 `CleanupExclusionStore`，测试模式仅用内存集合）。
  - 四语 `.resx` 增至 **1,940 键**（0 缺失、0 重复）。

| 检查 | 结果 |
|---|---|
| Release 构建（`TreatWarningsAsErrors`） | 通过，**0 警告 / 0 错误** |
| 全量单元测试（`OpenPCManager.Tests`） | 通过，**1,144 / 1,144**（0 失败 / 0 跳过） |
| 四语 `.resx` 键名一致性检查 | 通过，**1,940 键**（0 缺失、0 重复） |
| 交互式 `tools\ui-smoke.ps1`（`win-arm64`） | **`PASS`（`exit=0`）** |
| 离屏截图目检（`zh-Hans`） | `v060-home-icon03-zh.png`、`v060-recovery-center-zh.png`、`v060-space-history-zh.png`、`v060-workbench-explain-zh.png` 均已核对通过 |
| 推送 / 打标签 | **未执行**（待负责人确认） |

## v0.5.1 开发与本地验收（2026-12-28，未推送 / 未打标签）

- **核心功能与界面集成（`4404074`、`d3fc5c4`）**：
  - **Defender 高级安全可视化闭环（`DefenderAdvancedView`）**：ASR 规则（关闭/审核/阻止）、受控文件夹访问（CFA）、排除项风险审计、事件与持久化审计（IFEO / 非微软根证书 / 浏览器扩展），写操作仅在安装版经 `ApprovalGate` + Helper 执行并支持回滚，便携版严格只读。
  - **官方运行库与软件更新中心（`Uninstall` 3 段标签）**：`已安装 | 软件更新 | 官方运行库`；WinGet 执行接入统一批准框与官方源确认（零静默同意参数）。
  - **诊断与修复工具箱升级为 7 标签（`ToolboxView`）**：新增 BYOK DPAPI 哈希信誉查询（默认禁用，绝无硬编码密钥）、User/Machine PATH 编辑清理与恢复（`HelperOperation 18/19`）、结构化 Hosts 备份编辑器与关键域名保护（`HelperOperation 20/21`）；补齐 `HelperOperation 22`（Defender 策略与回滚）。
  - **空间与进程增强**：相似图片感知哈希去重与扩展名占比面板（`SimilarImagesViewModel` / `ExtensionStatsAnalyzer`）、加速页可展开进程详情抽屉（`ProcessDetailInspector`）、端口占用温和关闭策略（`PortProcessPolicy`）。
  - **App 单例与版本对齐**：`Directory.Build.props` 与 `PcctlMcpServer` 升至 `0.5.1`（保持 16 个严格只读 MCP 工具）。
- **独立安全审查修复（`d48f8f0`）**：
  - **Codex review（`bd76fa6..d3fc5c4`，`--focus security`）**：`partial`（diff 在 626 KB 截断），0 P0 / 3 项已核实 P1 全部修复并补回归测试：`SetCfaMode`/`RollbackBackup` 清空 `DefenderTarget`（`SetBackupId` 保留 UI 目标并展示校验错误）；网络连接关闭前固定 `ProcessStartTimeUtc` 与可执行路径并实行 PID 复用 >2s  fail-closed 保护。
  - **未完成项（如实记录）**：`Pi DeepSeek` 与 `Pi Kimi` 评审请求均因 `opencode.hicyou.de:443` 连接超时未返回正文。
- **切壳内存泄漏根治（`e0b28dd`）**：
  - 根因为 `MainWindow.ShellHost` 每次切壳重建 `ClassicShell`/`SimpleShell` 导致 `TitleBar` 事件订阅残留。改为 `<Grid x:Name="ShellHost" />` 按窗口懒缓存两套外壳并切换 `Visibility`（主题/对比度变化时仍重建窗口）。
  - **双架构 `tools/ui-smoke.ps1 -Stress`（40 次切壳）**：`win-arm64` 从 `415 → 572 MB (+157 MB)` 降至 **`292 → 275 MB (-17 MB)`**（句柄 `710 → 704`）；`win-x64` 从 `503 → 746 MB (+243 MB)` 降至 **`397 → 406 MB (+9 MB)`**（句柄 `784 → 773`），双架构均 `PASS`。
- **本地化、图标与安全驾驶舱重设计（`fd5121a`、`b9fd2ef`）**：
  - 补齐全部 **39 项 Defender 动态词条**（14 `Asr_*`、7 `cfa.*`、18 `exclusion.*`）四语 `.resx` 翻译及排除项原因本地化，并新增永久对齐回归测试 `DefenderAdvanced_AllDynamicKeys_ExistInAllFourResxFiles`；四语 `.resx` 增至 **1,742 键**（0 缺失、0 重复）。
  - 新增 **16 枚统一风格 3D Fluent PNG 功能图标**（`160×160` 透明底，`Assets/Icons/*.png`），替换“更多”“清理”枢纽及服务/系统清理/整理/工具箱单色占位图标。
  - 重设计 **4 标签安全驾驶舱**（`安全概览 | 病毒查杀 | 防护加固 | 安全审计`），移除旧版 CPU/内存/磁盘/网络折线图历史包袱与重复标题，6 张离屏截图均已核对通过。
  - 生成 **26 枚产品图标（`AppIcon.ico`）候选方案**供负责人挑选（仓库内 `AppIcon.ico` 尚未替换）。

| 检查 | 结果 |
|---|---|
| Release 构建（`TreatWarningsAsErrors`） | 通过，**0 警告 / 0 错误** |
| 全量单元测试 | 通过，**1,131 / 1,131**（0 失败 / 0 跳过） |
| 切壳压力测试（`ui-smoke.ps1 -Stress`，40 次） | `win-arm64` `292 → 275 MB (-17 MB)`、`win-x64` `397 → 406 MB (+9 MB)`，均 **`PASS`** |
| 隔离 8 包发布矩阵（`artifacts\v0.5.1-rc2\release\`，避开运行中的 PID 484） | 4 个便携 ZIP 均 `HelperLeaks=0, Missing=0`，4 个安装包就绪，**8/8 `SHA256SUMS.txt` 与 `winget-hashes.txt` 校验一致**（x64 setup SHA-256 `9FE1E1D2...`、arm64 setup SHA-256 `A2DFB35C...`） |
| 重设计安全页快速 `tools\ui-smoke.ps1`（`win-arm64`） | **`PASS`（`exit=0`）** |
| `pcctl.exe mcp` 版本核验（本地） | `initialize` 返回 `serverInfo.version = "0.5.1"`（16 只读工具） |
| `VM 720` Windows 11 x64 实机验证 | 第 1 轮：静默安装 `0`、6 项关键文件与三语卫星 DLL `True`、`Helper --pipe invalid!` 退出码 `2`、静默卸载 `0`（注：首轮测试脚本提前关闭 stdin 导致 MCP 输出为空，本地复测已确认 `0.5.1`）；第 2 轮：`VmOpVerifier.exe` **Op 17 `DismCheckHealth`、Op 18/19 机器 PATH 应用/可信备份/精确还原、Op 20 关键域名拦截与正常保存、Op 21 Hosts 精确还原、Op 22 非法回滚拒绝 + CFA 审核切换与精确回滚全部通过（`VM_VERIFY_V051_TOTAL_FAILURES=0`）**；已清理临时文件、停用临时 HTTP 服务并关机（`status: stopped`） |
| 推送 / 打标签 / 替换 `AppIcon.ico` | **未执行**（待负责人确认与挑选图标编号 `#01`–`#26`） |

## v0.5.0 发布（合入 Wave 0–3 + 可选多引擎杀毒增强，2026-12-28）

- **Wave 0（`v0.5 M1`，`b227f38`）**：系统缓存清理（`HelperOperation.CleanSystemCache = 14`）、空目录与失效快捷方式（仅移入回收站）、精选规则库扩至 **102 条**（`BuiltInRevision = 6`）、托盘只读提醒（默认关闭）。
- **Wave 1（`v0.5`，`952b7c9` / 审查修复 `c591302`）**：Defender 排除项/ASR/CFA/VBS/BitLocker/LSA 只读审计与安全加固、用户清理排除双层过滤、系统大项评估、右键菜单深化、弹窗 3 秒准星定位、WinGet 离线默认检查、僵尸卸载项检测、第三方服务治理（`HelperOperation 15/16`）、桌面悬浮监控窗（默认关闭）、硬件健康历史/导出、防火墙规则审计、`pcctl mcp` 扩展至 12 工具。
- **Wave 2（`v0.6`，`23dc441` / 审查修复 `209f6ac`）**：扩展名占比面板、相似图片感知哈希去重（仅移入回收站）、自定义纯缓存规则策略、文件占用定位（Restart Manager）、进程详情、端口关联、Defender 事件日志、IFEO/非微软 Root CA/浏览器扩展持久化审计、电源与 Wi-Fi/Traceroute 诊断、`pcctl health/network/hardware/audit` 与 `pcctl mcp` 16 工具、脱敏配置导出/导入。
- **Wave 3（合入 `v0.5.0`，原规划 `v0.7`，`01c7883` / 集成 `adb3054` / 终审修复 `753004b` / Op 16 实机修复）**：
  - **诊断与修复工具箱（`ToolboxView`，`More` 卡片 6，经典顶栏保持单行 10 标签）**：6 段标签（DLL/PE 依赖与签名/启发式只读分析、Windows 白名单修复箱经 `ApprovalGate` + `HelperOperation.RunRepairAction = 17`、文件占用定位、`.reg` 只读安全预览与高危值名规则、流式文件哈希与签名比对、环境变量 PATH 只读诊断）。
  - **可选多引擎杀毒增强（默认 `MultiEngineScanEnabled = false`，仅 Microsoft Defender）**：保持 `GPL-3.0-or-later` 不变；支持可选子进程只读引擎（`Loki-RS` 推荐、`Sylvode SD`、`ClamAV` CLI、`YARA-X`）与内置零依赖 `PeHeuristicScorer`（预留 `IPeRiskScorer` 接口供后续 EMBER2024 扩展）；提供官方 HTTPS 下载引导、带 SHA-256 二次确认的 ZIP/EXE 安全导入、Scoop/WinGet（零静默同意参数）命令复制；接入 `DefenderEngineAdapter` 与如实的完成/不可用/失败/截断状态汇总。
  - **手动软件更新检查（`AllowOnlineUpdateCheck = false` 默认纯离线）**：不随启动运行、不下载或执行安装包，仅校验官方 HTTPS Release URL 并展示 SHA-256 摘要；同时交付 `docs/rulepack-production-keys.md`。
  - **四语 `.resx` 全面对齐**：`Strings.resx` / `zh-Hans` / `zh-Hant` / `de` 各 **1,538 键**（0 缺失、0 重复）。
  - **三方预发布交叉安全审查（`Codex + Pi DeepSeek + Pi Kimi`，`--base 209f6ac --focus security`）**：P0 × 0；全部确认的 P1/P2 已核实修复并补回归测试（`WindowsRepairExecutor` 句柄固定无跟随删除、`HelperClient`/`Helper`/`HelperDispatcher` 端到端取消令牌转发、`LocalFilePathGuard` 统一本地/非 UNC/非链接/非云占位校验、`DefenderEngineAdapter` 与不完整扫描提示、`HashReputationClient` 禁重定向与 1 MB 读取上限及未配置态 UI 隐藏、`HostsEditorManager` 换行注入/重解析/恢复门禁、`RegFileParser` 高危值名规则、`EngineSetupManager` PATH 排除 `%TEMP%`/`Downloads` 与导入确认、`EnvPathManager` 备份路径与控制字符校验）。
  - **实机 `VM 720`（Windows 11 x64）捕获并修复真实缺陷**：`WindowsHelperBackend.cs:1951` 对继承受保护目录 ACL 的 `service-backups.json` 误传 `requireProtectedDacl: true`（同文件其余 7 处文件校验均为 `false`），导致 Op 16 恢复必然失败。修复后重跑验证 **`VM_VERIFY_TOTAL_FAILURES=0`**（Op 17 `DismCheckHealth`、Op 14 `WindowsUpdateDownload`、Op 15 禁用 `Start=4`、Op 16 恢复 `Start=3`、`NetworkRepairManager` HKCU 代理冲突保护拒绝覆盖 `127.0.0.1:9999` 全部通过）。

| 检查 | 结果 |
|---|---|
| Release 构建（`TreatWarningsAsErrors`） | 通过，**0 警告 / 0 错误** |
| 全量单元测试 | 通过，**1,077 / 1,077**（0 失败 / 0 跳过） |
| 隔离 8 包发布矩阵（预打包验收目录 `artifacts\v0.7.0\release\`；推送 `v0.5.0` 标签后 CI 自动构建正式 `v0.5.0` 产物） | 4 个便携 ZIP 均 `HelperLeaks=0, Missing=0`，4 个安装包就绪，**8/8 `SHA256SUMS.txt` 校验一致** |
| 交互式 `tools\ui-smoke.ps1`（双架构） | `win-arm64` 与 `win-x64` 均 **`PASS`（`exit=0`）** |
| `VM 720` Windows 11 x64 实机验证 | 静默安装 `0`、三语卫星 DLL `True`、安装目录 ACL 受保护、`Helper --pipe invalid!` 退出码 `2`、`pcctl health/network/hardware/audit` 全 `0`、`pcctl mcp` 16 工具、Op 14/15/16/17 + HKCU 冲突保护 **`VM_VERIFY_TOTAL_FAILURES=0`**、静默卸载 `0`、已清理临时文件并关机 |
| 推送 / 打标签 | **按负责人确认对齐并推送 `v0.5.0`** |

## v0.4.0 发布完成（2026-12-28）

- **M1（`5836783`）**：清理与空间分析合并为“清理”枢纽，残留治理/操作记录/弹窗拦截/右键菜单归入“更多”；新增顶级“网络”诊断驾驶舱（`DnsClient 1.8.0` Apache-2.0、默认纯离线零外发包、分层连通性排查、TCP/UDP 活动连接与进程映射、可备份回滚 DNS 刷新与用户代理关闭/恢复）。
- **M2（`9098dc7`）**：引入 `Hardware.Info 110.0.0.1`（MIT），零第三方内核驱动读取 CPU/内存/GPU/主板/BIOS、`MSFT_PhysicalDisk` 与原生 `IOCTL_BATTERY_QUERY_INFORMATION` 电池健康；扩展安装版 `OpenPCManager.Helper` 只读操作 `ReadStorageReliability = 13`（`MSFT_StorageReliabilityCounter` + NVMe Health Log `0x02`）；新增第 10 个经典顶部标签“硬件”（`960×620` 单行完整展示），537/537 单元测试通过。
- **M3（`835748a`）**：清理规则从 64 条扩展至 **80 条**（23 自写 + 57 逐字审核 Winapp2.ini，版本 `5`）；新增离线 ECDSA P-256 签名脚本 `tools/rulepack-sign.ps1` / `rulepack-sign.cs`（拒绝将私钥写入仓库）；`pcctl mcp` 只读工具从 8 个扩展至 **10 个**（新增 `get_network_status`、`get_hardware_health`）；补齐高对比度分段标签选中框、`packaging/winget/` 模板与 `README`/`handoff`/`progress` 同步；`VM 720` Windows 11 x64 完成安装、ACL、10 工具 MCP JSON-RPC、`Helper --pipe invalid!` 与卸载实测。
- **M4（`579a45f` + 收口提交）**：升级至 `0.4.0`；完成 Pass A（Codex + Pi DeepSeek + Pi Kimi）与 Pass B（Codex + Pi DeepSeek）多模型只读交叉审查，证伪 2 项 Kimi 误报并修复全部已核实 P1/P2（含 `App.xaml.cs` fail-closed 顺序、UI 线程异步后台加载、`HardwareViewModel` `_baseSnapshot` 重测、`NetworkRepairManager` 备份刷新与冲突保护、`rulepack-sign.cs` 防覆盖与 Windows ACL）；新增 14 项回归测试用例；**554 / 554 单元测试通过、0 警告**；`artifacts/v0.4.0/` 8 包矩阵与 4 便携版审计（`HelperLeaks=0, Missing=0`）完成；双架构交互式 `tools/ui-smoke.ps1`（`win-arm64` / `win-x64`）均 **`PASS`（`exit=0`）**。详见 [release-checklist-v0.4.md](release-checklist-v0.4.md)。

## v0.3.0 发布完成（2026-12-27，`2f7da2d`）

- 完成大文件清理、三级哈希重复文件查找（仅移入 Windows 回收站、强制保留每组至少 1 份）、8 工具只读 stdio MCP 服务器（`pcctl mcp`）、ECDSA P-256 签名规则包校验与导入。
- 双架构交互式 `tools/ui-smoke.ps1`（`win-arm64` / `win-x64`）均 `PASS`（退出码 `0`）；`VM 720` Windows 11 x64 完成安装、`D:PAI` ACL、MCP JSON-RPC、回收站 `rb-probe.exe` 实测、升级与卸载，并已回滚至 `clean-baseline`。

## 阶段 4 第一批：加速、启动项与向导真实接入（2026-12-27）

完成：

- **加速（[BoostModels.cs](../src/OpenPCManager.Core/Boost/BoostModels.cs)、[ProcessManager.cs](../src/OpenPCManager.Windows/ProcessManager.cs)）**：仅列出当前用户与当前会话的非保护后台程序（过滤系统、安全软件、桌面壳、自身、祖先进程、`System32/SysWOW64/WinSxS/SystemApps` 及 `ProcessBreakOnTermination` 关键进程）；经 `ApprovalGate` 签发一次性 `ApprovedProcessClose` 能力令牌后，核对 PID + 启动时间 + 可执行文件路径，仅发送 `CloseMainWindow` 正常关闭请求（**绝不 `Process.Kill`**），如实报告已关闭/仍在运行数量及估计释放内存。
- **启动项（[StartupModels.cs](../src/OpenPCManager.Core/Startup/StartupModels.cs)、[StartupBackupStore.cs](../src/OpenPCManager.Core/Startup/StartupBackupStore.cs)、[StartupEngine.cs](../src/OpenPCManager.Core/Startup/StartupEngine.cs)、[StartupManager.cs](../src/OpenPCManager.Windows/StartupManager.cs)）**：读取当前用户与全机（`HKCU`/`HKLM` `Run`/`RunOnce`、启动文件夹、登录触发计划任务）；**禁用前先落盘备份原状态（备份失败即中止写入）**，仅对当前用户非保护项通过 Windows 官方 `StartupApproved` 二进制值或计划任务 `Enabled = false` 执行可逆禁用（不删除启动项），写入后读回校验，恢复时精确还原原值（原无 `StartupApproved` 时删除新增值）；全机与高权限任务标为只读（待第二批 Helper）；经一次性 `ApprovedStartupChange` 能力令牌执行。`CleanScope.ForRealUser` 扩展独立 `startup-backups` 子目录，且禁止隔离恢复写入该目录。
- **界面与向导（[ListPages.cs](../src/OpenPCManager.App/ViewModels/ListPages.cs)、[WizardViewModel.cs](../src/OpenPCManager.App/ViewModels/WizardViewModel.cs)、[OverlayViewModel.cs](../src/OpenPCManager.App/ViewModels/OverlayViewModel.cs)、[PagesView.xaml](../src/OpenPCManager.App/Views/PagesView.xaml)）**：真实模式下加速页/启动项页/经典向导全部走真实后端与统一确认框（`--scan-root` 模式保持示例数据以维持测试隔离）；启动项页新增“已禁用（可恢复）”和“受保护或全机启动项（只读）”分组及刷新按钮。
- **验证**：Debug 构建 0 警告、0 错误；单元测试 **309 / 309 项通过**（新增 [Stage4BoostStartupTests.cs](../tests/OpenPCManager.Tests/Stage4BoostStartupTests.cs)，全程使用内存假后端与临时目录，未改动本机注册表、计划任务或进程）。按负责人约定，独立 `pi-review`、交互式 `ui-smoke` 与便携版重发留待阶段 4 第二批合并后统一执行。

## 阶段 3 alpha 1 收口：低风险真实目录开放与 4 项 P2 修复（2026-12-27）

完成：

- **开放 alpha 1 低风险真实用户目录清理**：四层纵深限制（界面 → `ApprovalGate(maxRisk: Risk.Low)` → `CleanupEngine(maxAllowedRisk: Risk.Low)` → `CleanScope.ForRealUser`）。仅允许 `Risk.Low` 规则确认后清理；`Risk.Review` 自动降级只读预览并提示 `Preview_AlphaLowOnly`。若 `%LocalAppData%` 等根目录异常或为重解析点，启动自动失败关闭回退到只读预览。
- **P2-1（`--scan-root` 收紧）**：`FileCleaner.TryCreateTestScope` 强制要求 `--scan-root` 严格位于 `%LocalAppData%\Temp` 下且携带非链接 `.openpcmanager-test-root` 所有权标记；无效时向 stderr 输出原因并以退出码 `2` 终止，绝不回退到真实用户目录。已同步更新 `tools/ui-smoke.ps1`。
- **P2-2（隔离恢复异步与确认）**：`HistoryViewModel.RestoreQuarantine` 改为先经统一确认弹窗、再在后台线程执行，并接入 `CancellationToken`（取消时按句柄回滚已写目标文件、返回 `RestoreStatus.Cancelled` 并保留隔离副本）；移除重复 `History.Load()`。
- **P2-3（清空/恢复专用能力令牌）**：新增 `ApprovedQuarantinePurge`（`FrozenSet<string>` 不可变集合 + JSON 数组 SHA-256 + 恒定时间比对 + GUID-N 校验）与 `ApprovedQuarantineRestore`；`QuarantineStore.Restore` 新增 `CleanScope.AllowsRestoreTarget` 禁止向 `journal`/`quarantine` 目录还原。
- **P2-4（句柄相对目录删除）**：`NativeFiles.OpenRelative`（`NtOpenFile`）+ `EnumerateDirectoryChildren`（`FILE_FULL_DIR_INFO` `14/15`）替换 `DeleteVerifiedDirectoryHandle` 内的按路径枚举和二次打开，并限制最大递归深度 `64`。
- **独立评审（`pi-review` 两路，`deepseek-v4.1-flash` `--thinking low`）**：0 P0；2 P1（`ApprovedQuarantinePurge.EntryIds` 可变与缺哈希复核、后台恢复缺取消令牌与回滚）及 P2-2/3/4/双次刷新/文档脱节已全部核实修复并补回归测试（注：`QuarantineStore.Empty()` / `Restore(string)` 裸方法暂保留公开以兼容现有单元测试，App 层已只走能力令牌重载）。

## 阶段 3：安全清理（B1–B6 自动化验收，2026-12-27，未对真实目录开放）

完成：

- **B1–B4（本地提交 `ed16652`）**：`ApprovalGate` 绑定方案内容 + 快照 `ContentHash()` + 10 分钟有效期并签发一次性 `ApprovedExecution`；`IFileCleaner` / `FileCleaner` 与 `IFileReader` 彻底分离，句柄校验后通过同一句柄删除/隔离/回滚，检测并跳过额外 NTFS 数据流（ADS），保留并恢复原始 DACL；`OperationJournal` 追加写 + 每行刷盘（`Flush(flushToDisk: true)`）；`QuarantineStore` 30 天保留、外部 `.locks` 锁、受保护用户独占 ACL；`CleanScope` 拦截盘符根、系统/用户敏感目录及祖先目录和 8.3 别名。
- **B5（本地提交 `7435bf8`）**：两套界面的工作台、经典大字报告、方案对比与“打开 pcctl 计划”接入统一确认→执行（进度与取消）→结果流程；操作记录与隔离区页面接入真实日志与隔离项（冻结确认 ID 集合、读取失败显式提示与重试）；`--scan-root` 缺失时严格回退只读预览；5 张离屏截图（浅/深、中/英、简约/经典）已获负责人确认。
- **B6**：新增 [Stage3AcceptanceTests.cs](../tests/OpenPCManager.Tests/Stage3AcceptanceTests.cs)，包括独立 `DirectoryState` 前后对比工具、混合清理+隔离+恢复+受保护同名文件测试、`pcctl` 严格只读边界验证、经典/简约共用 `ApprovalGate` 防篡改验证，以及基于真实子进程 `Process.Kill(entireProcessTree: true)` 的中断恢复测试（杀进程后重启可准确恢复 `Deleted`/`Quarantined`/`InProgressInterrupted`/`NotStartedFiles`，并无损恢复已隔离文件）。

| 检查 | 结果 |
|---|---|
| Debug 构建（警告视为错误） | 通过，0 警告、0 错误 |
| 单元测试 298 项 | 通过（`+298 / x0 / ?0`） |
| 便携版发布（`tools/publish.ps1`） | `win-arm64` 157.5 MB（280 文件）、`win-x64` 147.0 MB（281 文件） |
| Codex 安全评审（B1–B4 5 轮，B5 11 轮完成 + 第 12 轮网络断连） | 所有已核实 P0/P1 已修复并补回归测试 |
| `pi-review`（`deepseek-v4.1-flash`，`--thinking low` 分两路） | 0 P0；3 项 P1（关闭窗口拦截与退出等待、标记校验下沉全入口、命中标记后重申受保护 ACL）已修复并纳入 `7435bf8`；4 项 P2 留待 alpha 1 决策记录 |
| 原生 x64 Windows 11 虚拟机验证（`bendi-pve` `VM 720`，基于 `360@base-20261028` 克隆） | **通过**：Windows 11 企业版 LTSC Build 26100 x64（`x86-64-v2-AES`），Defender 实时防护开启（`1.467.186.0`）；非管理员标准用户 `opcmuser` 跑完 298/298 原生 x64 测试（10.1–10.2s，0 失败/0 跳过）；真实 Edge `159.0.4402.78`（240+ 文件，含 `Bookmarks`/`Login Data`/`Network\Cookies`/`Preferences`）下 `pcctl` 只读扫描 `complete`、0 路径/用户名泄漏、0 受保护文件命中、`execute`/`approve` 均退出码 2；独立 `VmB6Verifier` 对真实 Edge 镜像执行清理+隔离+恢复（删除 31、隔离 1、跳过 2［占用 `InUse` + 只读 `ReadOnly`］、失败 0、DACL 受保护 `D:P`、逐位恢复 `app.dmp` SHA-256 与修改时间一致、重复批准被拒绝），清理后真实 Edge 重启退出码 0 且 `Bookmarks`/`Preferences` 仍为合法 JSON；`winlab` 桌面会话 1 内原生 x64 截图与 `tools/ui-smoke.ps1` 均 `PASS`（退出码 0，按键与焦点恢复未跳过）。注：真实用户目录直读对照测试一次因后台 Edge 子进程尚未完全退出导致文件计数 `281→279`，前一次已退出状态对照测试为完全一致（`Check 3 PASS`） |
| 交互式 `tools/ui-smoke.ps1 -Stress`（ARM64 与 x64 发布版） | 均 `PASS`（退出码 0，按键与焦点恢复未跳过） |
| 界面来回切换 50 次，10 次 → 50 次 | ARM64：328 → 522 MB，句柄 701 → 703，1 窗口，最慢 1120 ms；x64（模拟）：416 → 657 MB，句柄 779 → 779，1 窗口，最慢 1934 ms。**私有内存增长仍存在，根因未查** |
| 对真实用户目录开放删除 | **未开放**（仍强制要求 `--scan-root`） |

已处理的 4 项 `pi-review` P2（已在上方 alpha 1 收口节记录完成）：
- `--scan-root` 已收紧为可信临时目录 + `.openpcmanager-test-root` 标记。
- 隔离区单个“恢复”已改为异步 + 统一确认 + 可取消回滚。
- 清空与恢复隔离区已改用不可变一次性能力令牌（`ApprovedQuarantinePurge` / `ApprovedQuarantineRestore`）。
- `DeleteVerifiedDirectoryHandle` 已改为基于 `NtOpenFile` + `FILE_FULL_DIR_INFO` 的相对句柄枚举与删除。
- 后续可选收紧：`QuarantineStore.Empty()` / `Restore(string)` 裸入口改为 `internal`（需同步调整 `CleanTests` 为能力令牌调用）。

## 阶段 2 收尾与评审修复（2026-12-26，已确认进入阶段 3）

完成：

- **A3 测试补齐**：补充扫描前后不跟随链接的目录状态比对（含大小与链接目标）、空结果、无浏览器、全部拒绝访问、同一快照下 UI 与 CLI 一致性，以及 `pcctl` 错误路径不泄漏用户名与路径。
- **评审修复（1–8 + Codex P2-1）**：`FileReader.Probe` / `List` 统一走 `\\?\` 扩展路径；`Scanner` 在打开句柄后复核 `MinAgeDays`；`SnapshotStore` 补齐未来时间上限、枚举合法性、`Links >= 0` 和全局唯一路径校验；`PlansViewModel` 真实扫描 0 字节项单位统一显示 `0 KB`；`PaletteViewModel` 按组合计算跨候选项硬链接；`ReportViewModel.ProcessCommand` 增加 `CanExecute`；`SecurityReader` 显式释放 WMI/COM 对象；资源冻结与订阅清理（高对比度下重建窗口仍重读 `SystemColors`）。新增 6 项回归测试。
- **A2 真实目录只读验证**：`pcctl scan` 与界面扫描结果在全部 8 条规则、35,276 个文件、15,878,998,942 字节上逐项一致；原生 `OpenFileDialog` 打开 `pcctl plan` 文件预览显示 `4 items, 561 MB` 且无确认按钮。

| 检查 | 结果 |
|---|---|
| Debug 构建（警告视为错误） | 通过，0 警告 |
| 单元测试 242 项 | 通过（`+242 / x0 / ?0`） |
| `tools/ui-smoke.ps1 -Stress`（ARM64 与 x64 发布版） | 均 `PASS`，按键检查未跳过 |
| 界面来回切换 50 次，10 次 → 50 次 | ARM64：338 → 513 MB，句柄 655 → 666，最慢 1422 ms；x64（模拟）：423 → 641 MB，句柄 750 → 748，最慢 1742 ms。**私有内存增长尚未消除，根因未查** |
| Codex 增量独立评审 | 0 P0、0 P1；1 P2（高对比度配色刷新）已修复 |
| x64 实机、高对比度实机切换、读屏软件、其他缩放比例、第三方杀毒软件、FsCheck 属性测试 | **未做** |

## 阶段 2：接入 FluentCleaner 解析器和 Winapp2 规则（2026-12-26）

完成：

- 按原方案引用 FluentCleaner：git 子模块固定提交，只编译读取规则的 5 个源文件，代码未改。
- 与原方案不同：**不用它的软件安装检测**。检测只可能让缓存漏掉，目录不存在本来就没有结果。
- Codex 和 pi 交叉评审后：读取已存的扫描时，核对目录确实是当前用户的、每个文件确实在对应规则范围内（阶段 3 删除会依赖它）；多个位置共用目录时跳过项不再重复计数。
- 审核后开放 19 个 Winapp2 条目（[审核记录](rules.md)）。未开放的里面，“Tencent QQ”条目会删除全部聊天记录；“VS Code”条目的 cookies 和 Local Storage 两行没有采用。
- 扫描器支持一条规则多个位置和路径通配符；Edge 和 Chrome 规则覆盖所有用户配置。
- 发布目录附带 LICENSE 和第三方声明。

| 检查 | 结果 |
|---|---|
| Debug 构建（警告视为错误） | 通过 |
| 单元测试 231 项 | 通过，含“聊天记录、登录数据、书签不被任何规则匹配”（构造的目录） |
| 本机只读 `pcctl scan` | 3.3 秒，结果完整，输出不含用户名；`plan`、`inspect` 各 0.5 秒读回 |
| 在装有各目标软件的电脑上逐一核对目录 | **未做** |

## 阶段 2：扫描器、pcctl、清理页接入真实扫描（2026-12-26，界面已确认）

完成：

- **扫描器**：8 条自写规则（临时文件、Edge 和 Chrome 缓存、缩略图缓存、崩溃转储、npm、Gradle、NuGet），只读，结果存为快照，保留 7 天。
- **pcctl**：`scan`、`clean inspect`、`plan`，只读，输出 JSON（[schema](schema/pcctl.schema.json)）；默认不含用户名和完整路径；没有批准和执行命令。
- **界面**：两套界面的清理页和方案对比页改为显示真实扫描结果。需要先点“开始扫描”；结果只能预览，不能批准，程序不删除任何文件。首页、体检和向导仍是示例数据。
- `tools/publish.ps1` 把程序和 `pcctl.exe` 发布到同一目录。
- 方案对比页可以打开 `pcctl plan` 的输出文件。只读取其中的扫描编号和项目编号，名称、大小、风险按本机快照重新计算；对不上就不打开；打开后仍只能预览。这一项只做了单元测试和离屏截图，**文件选择框没有实际点过**。

| 检查 | 结果 |
|---|---|
| Debug 构建（警告视为错误） | 通过 |
| 单元测试 182 项 | 通过 |
| `tools/ui-smoke.ps1 -Stress`（人工构造的扫描目录；ARM64 与 x64 发布版） | 通过，扫描前后文件未变化 |
| 界面来回切换 50 次，10 次 → 50 次 | ARM64：417 → 348 MB，句柄 651 → 656；x64（模拟）：369 → 458 MB，句柄 735 → 724。x64 内存增长两次都出现，原因未查 |
| 发布体积（含 pcctl，自带运行时） | arm64 157.3 MB、x64 146.8 MB |
| 离屏截图 | 扫描前、扫描完成、预览、方案对比、计划文件；中英文、深浅色、大字 |
| 合并 pcctl 之后的发布目录 | 程序和 pcctl 能启动，界面点击测试通过，按键检查未跳过 |
| 通过界面扫描真实用户目录 | **未做**（只跑过一次命令行版的真实只读扫描） |
| 高对比度、读屏软件、其他缩放比例、x64 实机、装有会拦截读取的杀毒软件的电脑 | **未测** |

评审（Codex 与 pi 交叉）后修复的问题：

- 一个文件被两条规则各链接一次时，单独清理其中一项会被算成能释放空间。
- 扫描过程中目录被换成联接时，可能读到范围外的内容。
- `clean inspect` 对不完整的扫描返回成功；手工改过的快照文件会让 pcctl 崩溃；隐藏用户名时替换过多；写了一半的快照不会清理。
- 重新扫描后，经典界面会把上一次的勾选带进新结果（已加测试，修复前会失败）。
- 方案对比页和预览不提示“扫描不完整”；经典界面扫描后没有重新扫描入口；快照没存上时仍显示 pcctl 命令；首次启动页的两个缩略图模型一直订阅扫描；大量文件时勾选和输入会重复计算。
- 打开计划文件时在界面线程读整个快照。

还没做：接入 FluentCleaner.Core 和 Winapp2 规则。

## 视觉重设计：把电脑状态做成天气（2026-12-26）

完成：两套界面重做；体检分数画成天空中太阳的高度，深色是同一片风景的夜晚；加速、启动项、软件卸载、残留治理、操作记录五页提前设计（示例数据）；风景和步骤图、11 个图标为本项目生成，不再用 Fluent Emoji；首次启动页显示两套界面的实时缩略图。

| 检查 | 结果 |
|---|---|
| Debug 构建（警告视为错误） | 通过 |
| 单元测试 99 项 | 通过 |
| 截图检查 | 中英文与长文本伪语言、深浅色、窄窗口、大窗口、大字；本机 200% 缩放 |
| 天空上白字对比度（抽样） | 平均 4.6:1 以上；最亮处个别点约 4.1:1 |
| 首页静止时处理器占用 | 0%（安全页每秒采样约 5% 单核） |
| 发布体积（自带运行时） | arm64 157.4 MB、x64 146.6 MB |
| 高对比度、读屏软件实际朗读、其他缩放比例、动效流畅度、x64 实机 | **未测** |

界面测试中发现并修复两个原有脚本暴露的问题：
- 切换界面时偶发弹出“设置保存失败”：别的程序正在读设置文件时，替换会被拒绝。现在重试约半秒。
- 卸载页第二次搜索后，列表项在无障碍界面树里丢失（与驾驶舱那次同类）。现在每次筛选生成新的行。

评审后另外修复：小屏幕上首次启动页和经典界面显示不全、标签被截掉；高对比度下看不出选中行；得分为 0 时显示空白；卸载页数量不随搜索变化；动效被打断时停在中间位置。

## 阶段 2 第一步：安全驾驶舱（2026-12-26，待你确认界面）

完成：“安全”页（简约、经典两套界面），读取本机 12 项防护状态、Defender 近 30 天拦截记录、处理器/内存/系统盘/网速。只读；需要处理的项目单独列出，可打开对应的 Windows 设置页。

本机读到的结果：2 项建议处理（PUA 防护处于审核模式、安全启动未开启），其余正常或可选。

| 检查 | 结果 |
|---|---|
| Debug 构建（警告视为错误） | 通过 |
| 单元测试 61 项 | 通过 |
| `tools/ui-smoke.ps1 -Stress`（ARM64 与 x64 发布版） | 通过，按键检查未跳过 |
| 界面来回切换 50 次，10 次 → 50 次 | ARM64：301 → 279 MB，句柄 643 → 644；x64（模拟）：329 → 356 MB，句柄 698 → 729，只测了一次，增长原因未查 |
| 发布体积（自带运行时） | arm64 156.2 MB、x64 145.4 MB |
| 截图检查 | 中英文、深浅色、大字 |
| “打开系统设置”按钮是否打开正确页面 | **未测** |
| 装有第三方杀毒、防护被关闭或过期的电脑 | **只有假数据单元测试** |
| 读屏软件实际朗读、x64 实机 | **未测** |

开发中发现并修复：
- 点“重新检查”后，检查项从无障碍界面树里全部消失（内容相同的列表项被复用了旧节点），画面上看不出。
- 多处列表项的朗读名称是类名或整串字段。
- 英文界面里混入系统返回的中文 Defender 名称。
- 命令中心多了“安全”一项后，冒烟测试的按键步数需要跟着改。

下一步：你确认驾驶舱界面后，做扫描模型和只读扫描器（开发方案第 7 节）。
## 1B 评审后修正（2026-12-26，已确认）

依据 [Codex 评审](reviews/2026-12-26-codex-astra.md)和复查结果。评审编号在括号里。

修正：
- 两处崩溃：命令中心输入全角数字（M04）、设置文件里语言值无效（M09）。
- “一键优化”不再默认勾选需要管理员权限的计划任务（H01）；崩溃转储从“旧日志”里分出，改为需确认（H05）。
- 所有流程经同一个批准入口（H02）；开发参数只能预览结果，不能批准（H03）。
- 无效空间目标不再显示“已达到”（M03）；两个方案各自显示编号（M05）；命令中心合并两个相同入口（M06）。
- 大字模式覆盖确认框和底部栏（M11）；确认框关闭后恢复焦点等键盘细节（M12）。
- 冒烟测试跳过按键检查时报 `PARTIAL`，并核对清单内容（M07、M08）。
- 深色清理页和命令中心的选中行：勾选框看不清、文字压在蓝底上。
- 经典界面最小窗口下标签栏换行，现在固定一行。
- 按你的反馈：标签图标垫白色圆底，深色和蓝色图标在蓝底和深色下看得清；焦点框只在键盘操作时出现，鼠标点击后不再有黑框（本机用鼠标点击和 Tab 键各验证过一次）。

| 检查 | 结果 |
|---|---|
| Debug 构建（警告视为错误） | 通过 |
| 单元测试 47 项 | 通过 |
| `tools/ui-smoke.ps1`（ARM64 与 x64 发布版） | 通过，按键检查未跳过 |
| 界面来回切换 50 次（ARM64 发布版） | 内存 295 MB（10 次）→ 250 MB（50 次），句柄 557 → 571，1 个窗口 |
| 发布体积（自带运行时） | arm64 155.8 MB、x64 144.9 MB |
| 截图检查 | 中英文、深浅色、960×620、大字；本机 200% 缩放 |
| x64 实机、高对比度、其他缩放、读屏软件、运行中改系统动画或透明设置 | **未测** |

仍未处理：
- 扫描快照、整数字节、文件身份、CLI 协议（H04、H06、H07、M01、M02）：已写入开发方案第 7 节，阶段 2 做。
- 高对比度和运行中系统设置变化（M13）：阶段 6。
- 许可证全文（M14）：首次公开发布前。
- 经典界面的直白名称（L02）、写死的示例统计（L03）、未完成页面的隐藏（L06）。
- `--screenshot` 会覆盖同名文件（M10 的一部分）。

## 1B 其余页面原型与视觉效果（2026-12-26）

完成：三栏工作台、命令中心（`Ctrl+K`）、方案对比与批准、大字体检报告、一步一步向导（示例数据）；Fluent 图标、Fluent Emoji、进场动效、磨砂玻璃和对应开关；项目改名 openPCManager。

| 检查 | 结果 |
|---|---|
| Debug 构建（警告视为错误） | 通过 |
| 单元测试 18 项 | 通过 |
| `tools/ui-smoke.ps1`（点击 + 按键） | ARM64 Debug、ARM64 与 x64 发布版通过 |
| 发布 win-arm64、win-x64（自带运行时） | 通过，约 156 MB / 145 MB，未裁剪 |
| x64 版运行 | 仅在 ARM64 上模拟运行，**未在 x64 实机验证** |
| 截图检查 | 浅色、深色、960×620 长文本、大字；本机 200% 缩放 |
| 高对比度、其他缩放比例、读屏软件 | **未测** |
| 关闭系统动画或透明效果时的表现 | **未实机切换测试**（只有代码判断） |
| 动效的流畅度 | **需要你实际观看**，截图看不出 |

开发中发现并修复：
- 经典顶部导航在切换页面后被重建，丢失键盘焦点。
- 命令中心打开后没有默认选中项，直接按回车无反应。
- 工作台复选框被截掉一半；窄窗口下筛选框被挤没。

当时的已知限制：最小窗口 + 大字 + 超长文本时经典顶部导航占两行（现已固定一行，长标签在标签内换行）。

## 1A 工程与主界面（2026-12-26，已确认）

完成：首次启动选择界面、简约首页、经典首页、两者切换、设置页（界面/外观/语言）、英文和简体中文、深浅色。其他页面是占位说明。

| 检查 | 结果 |
|---|---|
| Debug 构建（警告视为错误） | 通过 |
| 单元测试 6 项 | 通过 |
| `tools/ui-smoke.ps1` 点击测试 | ARM64 Debug、x64 与 ARM64 发布版通过 |
| 发布 win-x64、win-arm64（自带运行时） | 通过，约 144 MB / 155 MB，未裁剪 |
| x64 版运行 | 仅在 ARM64 上模拟运行，**未在 x64 实机验证** |
| 长文本（960×620 与默认尺寸截图） | 无裁切；经典版顶部导航换成两行 |
| 高对比度、125%–200% 缩放、纯键盘操作 | **未测** |

说明：
- 截图参数用 WPF 内部渲染，不含系统窗口边框。
- 点击测试用 .NET UI Automation 脚本。方案中的 winapp CLI 在 winget 源里没找到，尚未安装。
- 当时尚未配置 Git 提交者；现已提交。
