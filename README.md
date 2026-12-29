# OpenPCManager（开放电脑管家）

官网：[openpcmanager.com](https://openpcmanager.com) · 出品：[WebCasa（web.casa）](https://web.casa) · 开源协议：GPL-3.0-or-later

开源的 Windows 10 (2004+) / Windows 11 电脑管家（C# / .NET 11 / WPF / WPF-UI，GPL-3.0-or-later），提供“简约”和“经典”两套界面、四语言（English / 简体中文 / 繁體中文 / Deutsch），原生支持 **x64** 与 **ARM64**。

## 当前版本：v0.6.0

- **安全中心（六宫格 Bento 枢纽）**：顶部态势卡 + 6 张对称下钻卡片（病毒与威胁查杀、实时防护与防火墙、系统与硬件基线、家用系统加固清单、Defender 高级策略、安全审计与弹窗守护）；支持 ASR 攻击面减少规则、受控文件夹访问（CFA）、排除项风险审计、近 30 天拦截事件与 IFEO/非微软根证书/浏览器扩展持久化审计（系统级修改仅限安装版经 Helper 备份并可回滚）；提供可选多引擎只读查杀增强（默认关闭，仅使用 Microsoft Defender）。
- **安全清理与系统整理（102 条规则）**：精选规则库 + 离线 ECDSA P-256 签名规则包（`tools/rulepack-sign.ps1`）；扫描 → 方案 → 一次性审批（`ApprovalGate`）→ 文件句柄身份校验；拒绝重解析点与云端占位文件，真实模式默认仅开放 `Risk.Low` 规则，保留 30 天隔离区与操作日志；支持清理规则通俗解释卡片（如实标注恢复方式与绝不会影响范围）与一键加入排除列表；新增系统缓存评估清理（安装版 `HelperOperation 14`）与空目录/失效快捷方式整理（仅移入回收站）。
- **空间分析与媒体去重**：只读 Treemap 空间地图与扩展名占比、大文件清理、三级哈希重复文件查找、感知哈希相似图片去重（均仅移入 Windows 回收站，每组强制保留至少 1 份）与**磁盘空间变化追踪**（快照对比定位增长/减少最多的目录，支持基线选择与 30 份/5 MB 轮换）。
- **软件卸载、更新与官方运行库中心**：三段标签（已安装软件、WinGet 软件更新、微软官方运行库与依赖中心），支持僵尸卸载项检测与卸载后差异残留扫描；绝不下载散装 DLL，WinGet 动作经统一批准框且零静默同意参数；软件卸载始终保持普通权限，绝不经 Helper。
- **诊断与修复工具箱（7 标签）**：DLL/PE 依赖与签名只读分析、Windows 白名单修复箱（`HelperOperation 17`）、文件占用定位（Restart Manager）、`.reg` 只读安全预览、流式文件哈希校验与 BYOK DPAPI 哈希信誉查询（默认禁用，零硬编码密钥）、异步用户/系统 PATH 诊断清理与差异预览（`HelperOperation 18/19`，保留无权限/网络/未挂载/未展开变量路径，备份轮换上限 50 份与写后读回验真）、结构化 Hosts 备份编辑器（`HelperOperation 20/21`）。
- **默认离线网络诊断与防火墙审计**：读取本机网卡/代理/Hosts/活动连接（零外发包）；按需发起分层连通性排查、Wi-Fi/Traceroute 诊断与防火墙规则审计；提供可备份回滚的 DNS 刷新与用户代理关闭/恢复（带 5 字段外部修改冲突检测）。
- **免驱动硬件健康与电源诊断**：基于 `Hardware.Info`（MIT）与 Windows 原生电池/存储接口（零第三方内核驱动，禁止捆绑 `WinRing0`）读取硬件健康与电池趋势；安装版按需经 Helper 只读提权读取 S.M.A.R.T. / NVMe 健康日志；支持轻量桌面悬浮状态小窗（默认关闭）与脱敏报告导出。
- **更多守护工具**：**统一恢复中心**（集中展示隔离区与用户/系统 PATH、Hosts、代理、残留、右键菜单备份及操作日志，KPI 汇总与分类筛选）、残留治理、用户态弹窗守护（默认仅记录、温和 `WM_CLOSE`、准星定位）、5 类资源管理器右键菜单管理（`LegacyDisable` 可逆禁用）与第三方服务治理（仅禁用、硬锁系统核心服务、`HelperOperation 15/16`）。
- **加速与启动项**：优雅关闭后台程序组（不强杀，含可展开进程详情）与端口关联温和关闭；当前用户启动项可逆禁用与恢复（系统级操作仅限安装版 Helper）。
- **只读命令行与 MCP 服务 `pcctl`**：输出脱敏 JSON，提供 `scan` / `clean inspect` / `plan` / `health` / `network` / `hardware` / `audit` 与 `pcctl mcp`（16 个严格只读本地 stdio 工具，`0.6.0`，永不能批准、修改或执行删除）。

- **问题诊断向导、开发者中心、启动趋势与应用占用（v0.7）**：「更多」页新增 7 大故障场景诊断向导（附 HTML/Markdown/JSON 脱敏报告导出，区分未检测/权限受限状态）与开发者环境中心（只读探测 10 种工具链、WSL/Docker `.vhdx` 与 11 类构建缓存）；「启动项」新增**开机耗时历史趋势**（Event 100/101 与标准用户系统/Winlogon 事件回退，严格区分口径且不落盘慢应用名）；「空间分析」新增**应用占用**（本体/纯缓存/用户数据只读关联、全局硬链接去重、估算与实测分列）；软件管理支持导出已安装清单与 WinGet 忽略指定版本/运行中提示；双外壳底部提供轻量化全局任务中心状态胶囊。
- **主题风格与桌面小工具**：内置 9 套完整主题风格（晴空蔚蓝、软陶小屋、纯色极简、水墨丹青、像素往事、霓虹夜色、极光玻璃、植物手札、孔版海报）与安全外部主题包框架（[docs/theming-guide.md](docs/theming-guide.md)）；设计稿 `#9` 桌面右下角托盘小面板（3×2 快捷操作 + 实时仪表条 + 体检按钮）与 56px 圆形桌面悬浮球（内存/网络/游戏/综合模式）。
- **微软商店 MSIX 渠道**：支持无 Helper 纯用户态 MSIX 打包（`53660AlanM.openpcmanager` / Store ID `9N115CJ0V05T`，见 [packaging/msix/README.md](packaging/msix/README.md)），商店签名版自动隐藏外部更新器以符合 Microsoft Store 政策。
- **关于与开源鸣谢**：「更多」页提供完整开源项目鸣谢、WebCasa（`web.casa`）出品说明与官网 `openpcmanager.com` 入口。

## 安装版、便携版与微软商店版区别

- **便携版（`*-portable.zip`）**：仅包含 `openPCManager.exe` 与 `pcctl.exe`，**不包含**提权组件 `OpenPCManager.Helper.exe`；当前用户功能可用，系统级设置保持只读。
- **安装版（`*-setup.exe`）**：安装到 `Program Files\openPCManager` 并附带 `OpenPCManager.Helper.exe`，在管理员独占写的 `%ProgramData%\openPCManager\*` 下保存系统级备份；按需支持全机启动项、系统级右键菜单、失效服务仅禁用、Defender PUA/云保护/网络保护与关闭远程桌面。
- 两者均提供**自带运行时**与**框架依赖（`fd`，需本机安装 .NET 11 Desktop Runtime）**两种包。下载后请对照 `SHA256SUMS.txt` 校验；首个公开版本尚未申请代码签名，Windows SmartScreen 可能会提示未知发布者。

## 环境

- Windows 10 2004（19041）/ Windows 11 或更高（`x64` / `ARM64`）
- .NET SDK 11.0.101（见 `global.json`）
- 可选：Inno Setup 6（`ISCC.exe`，用于编译安装程序 `.exe`）

## 构建、测试与发布

清理规则解析器来自子模块，克隆时请一并拉取：

```powershell
git clone --recurse-submodules https://github.com/web-casa/openPCManager.git
# 已经克隆过：git submodule update --init
```

```powershell
dotnet build openPCManager.slnx -c Release
dotnet test openPCManager.slnx -c Release --no-build
dotnet run --project src/OpenPCManager.App

# 发布双架构便携版 + 安装包暂存目录（检测到 ISCC.exe 会自动编译安装程序）
powershell -ExecutionPolicy Bypass -File tools/publish.ps1 -IncludeInstallerStage

# 发布完整 8 包发版矩阵并生成 artifacts/release/SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File tools/publish.ps1 -AppVersion 0.6.0 -IncludeInstallerStage -IncludeFrameworkDependent -PackageRelease
```

界面自动化冒烟测试（需要已登录桌面，使用临时设置与测试目录）：

```powershell
powershell -ExecutionPolicy Bypass -File tools/ui-smoke.ps1 -Exe artifacts/win-arm64/openPCManager.exe
```

## 命令行 `pcctl`

```powershell
pcctl scan
pcctl clean inspect --scan-id <扫描编号> --candidate-id <项目编号>
pcctl plan --scan-id <扫描编号> --free-gb 20
```

默认隐藏用户名和完整路径。输出格式见 [docs/schema/pcctl.schema.json](docs/schema/pcctl.schema.json)。

## 开发参数

`--shell Simple|Classic`、`--theme System|Light|Dark`、`--lang en|zh-Hans|zh-Hant|de|pseudo`、`--page <名称>`、`--size 960x620`、`--workarea 960x516`、`--scan-root <目录>`（必须位于 `%LocalAppData%\Temp` 下且含 `.openpcmanager-test-root` 标记文件）、`--settings <文件>`、`--open palette|confirm|result|scan|preview|spacescan|largescan|dupscan|netprobe|netconn|hwstorage|hwbattery|tray`、`--plan <计划文件>`、`--query <文字>`、`--step <向导步骤>`、`--screenshot <png>`。已安装版本会自动禁用开发/截图覆盖参数。

## 文档

- [更新日志（CHANGELOG）](CHANGELOG.md)
- [隐私政策（PRIVACY）](PRIVACY.md)
- [安全策略（SECURITY）](SECURITY.md)
- [交接说明](docs/handoff.md)
- [进度记录](docs/progress.md)
- [多波次开发路线图](docs/roadmap.md)
- [规则包正式公钥说明](docs/rulepack-production-keys.md)
- [v0.2 规划与审查记录](docs/v0.2-plan.md)
- [v0.4 规划与里程碑](docs/v0.4-plan.md)
- [v0.3 发布核查清单](docs/release-checklist-v0.3.md)
- [WinGet 清单模板](packaging/winget/README.md)
- [清理规则与审核记录](docs/rules.md)
- [开发方案](docs/development-plan.md)
- [测试策略](docs/testing.md)
- [第三方组件与许可证](THIRD-PARTY-NOTICES.md)

## 许可证

GPL-3.0-or-later，见 [LICENSE](LICENSE)。
