<div align="center">

<img src="website/public/assets/icon-192.png" alt="OpenPCManager Logo" width="96" height="96" />

# OpenPCManager（开放电脑管家）

**透明、轻量、默认离线、可追溯、尽可能可恢复的开源 Windows 电脑管家**

[English](README.md) · **简体中文** · [繁體中文](README.zh-Hant.md) · [Deutsch](README.de.md)

[![Release v0.6.0](https://img.shields.io/github/v/release/web-casa/openPCManager?color=1769D2&label=Release)](https://github.com/web-casa/openPCManager/releases/tag/v0.6.0)
[![CI](https://img.shields.io/github/actions/workflow/status/web-casa/openPCManager/ci.yml?branch=main&label=CI)](https://github.com/web-casa/openPCManager/actions/workflows/ci.yml)
[![License: GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Windows-10%202004%2B%20%7C%2011%20(x64%20%2F%20ARM64)-0078D4)](https://github.com/web-casa/openPCManager/releases/latest)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4)](global.json)
[![Website](https://img.shields.io/badge/Website-openpcmanager.com-0EA5E9)](https://openpcmanager.com)
[![Microsoft Store](https://img.shields.io/badge/Microsoft%20Store-%E8%8E%B7%E5%8F%96-0078D4)](https://apps.microsoft.com/detail/9N115CJ0V05T)

[产品截图](#-产品界面一览) · [核心能力](#-核心能力全景) · [下载安装](#-下载与版本选择) · [CLI 与 MCP](#-只读命令行-pcctl-与本地-mcp-服务) · [安全架构](#-架构分层与安全模型) · [源码构建](#-从源码构建测试与打包)

<br />

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/hero-classic-dark.png" />
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/hero-classic-light.png" />
  <img src="docs/screenshots/hero-classic-light.png" alt="OpenPCManager 经典版首页" width="100%" />
</picture>

<sub>自动适配 GitHub 浅色 / 深色模式 · 原生支持 <strong>x64</strong> 与 <strong>ARM64</strong> · English / 简体中文 / 繁體中文 / Deutsch</sub>

</div>

---

## ✨ 产品定位与克制原则

**OpenPCManager（开放电脑管家）** 由 [WebCasa（web.casa）](https://web.casa) 出品，基于 `C# / .NET 11 / WPF / WPF-UI` 构建。我们坚持把“克制、透明、可恢复”放在第一位：

| 指标 | 实测表现 |
| --- | --- |
| **运行时内存（Windows 10 2004 x64）** | 经典版首页空闲 **`76.7 MB`** · 托盘 + 悬浮球 **`21.1 MB`**（`WorkingSetPrivate`） |
| **运行时内存（Windows 11 ARM64）** | 经典版首页空闲 **`96.7 MB`** · 托盘 + 悬浮球 **`19.2 MB`**（`WorkingSetPrivate`） |
| **安装包体积（v0.6.0）** | 自带运行时：`x64` `57.0 MB` / `ARM64` `51.5 MB` · 框架依赖（`-fd`）：**`13.8 MB`** |
| **默认网络行为** | **零后台外发请求**、零遥测、零广告、无需登录 |
| **系统侵入度** | **零第三方内核驱动**（硬件监测免驱动，绝不捆绑 `WinRing0`） |
| **自动化验证** | **`1,186 / 1,186`** 单元测试通过 · 已完成 Win11 `26100` 与 Win10 `2004 (19041)` x64 实机验收 |

### 我们绝不做的事

- ❌ 不做风险不可控的通用注册表垃圾清理
- ❌ 不做强杀进程、制造卡顿的“一键释放内存”
- ❌ 不做默认上传文件到云端、不捆绑推广或弹窗广告
- ❌ 不做强制常驻后台（托盘与悬浮球均按需开启）
- ❌ 不做自动关闭 Windows 更新或无差别驱动更新

---

## 📸 产品界面一览

> 以下截图均通过应用离屏渲染与隔离测试目录生成，不含任何真实用户隐私信息。

### 1. 经典与简约双外壳 · 浅色 / 深色模式

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/simple-home-light.png" alt="简约版首页" width="100%" /><br />
      <sub><strong>简约版首页</strong> · 清晰直观，聚焦空间余量与核心入口</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/hero-classic-dark.png" alt="经典版深色模式" width="100%" /><br />
      <sub><strong>经典版深色模式</strong> · 顶部大图标导航与夜间护眼配色</sub>
    </td>
  </tr>
</table>

### 2. 安全中心（六宫格 Bento）与透明安全清理

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/security-hub.png" alt="安全中心六宫格" width="100%" /><br />
      <sub><strong>安全中心</strong> · 态势总览 + 6 大下钻模块（查杀、防护、基线、加固、ASR、审计）</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/cleanup-explain.png" alt="透明安全清理" width="100%" /><br />
      <sub><strong>透明清理说明</strong> · 标明清理原因、恢复方式、绝不会影响项与 <code>pcctl</code> 复核命令</sub>
    </td>
  </tr>
</table>

### 3. 空间分析 Treemap 与开机耗时趋势

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/space-treemap.png" alt="空间分析 Treemap" width="100%" /><br />
      <sub><strong>只读空间地图</strong> · 跳过符号链接与云端占位文件，自动硬链接去重</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/boot-trend.png" alt="开机耗时变化趋势" width="100%" /><br />
      <sub><strong>开机耗时趋势</strong> · 区分冷启动口径，标准用户自动回退只读系统事件估算</sub>
    </td>
  </tr>
</table>

### 4. 问题诊断向导 · 诊断与修复工具箱 · 统一恢复中心

<table>
  <tr>
    <td width="33%" align="center">
      <img src="docs/screenshots/diagnostics-wizard.png" alt="问题诊断向导" width="100%" /><br />
      <sub><strong>7 大故障诊断向导</strong><br />导出 HTML / Markdown / JSON 脱敏报告</sub>
    </td>
    <td width="33%" align="center">
      <img src="docs/screenshots/toolbox-hub.png" alt="诊断与修复工具箱" width="100%" /><br />
      <sub><strong>7 标签工程工具箱</strong><br />PE 依赖、文件占用、PATH、Hosts、哈希校验</sub>
    </td>
    <td width="33%" align="center">
      <img src="docs/screenshots/recovery-center.png" alt="统一恢复中心" width="100%" /><br />
      <sub><strong>统一恢复中心</strong><br />集中查看隔离区、系统备份与操作日志</sub>
    </td>
  </tr>
</table>

### 5. 9 套内置主题风格与外部主题包

<p align="center">
  <img src="docs/screenshots/themes-showcase.png" alt="主题风格展示" width="100%" /><br />
  <sub>内置 <strong>晴空蔚蓝</strong>、<strong>软陶小屋</strong>、<strong>纯色极简</strong>、<strong>水墨丹青</strong>、<strong>像素时光</strong>、<strong>霓虹夜行</strong>、<strong>极光玻璃</strong>、<strong>植物手札</strong>、<strong>孔版海报</strong>，并支持安全外部主题包（见 <a href="docs/theming-guide.md">docs/theming-guide.md</a>）</sub>
</p>

### 6. 托盘快捷面板与 56px 四模式桌面悬浮球

<p align="center">
  <img src="docs/screenshots/desktop-widgets.png" alt="托盘面板与桌面悬浮球" width="100%" /><br />
  <sub>右下角托盘快捷面板（3×2 快捷操作 + 实时仪表条 + 上次开机耗时）与默认关闭、按需开启的 56px 圆形悬浮球（支持鼠标滚轮切换模式）</sub>
</p>

---

## 🧩 核心能力全景

| 模块 | 核心功能 | 权限与可逆性 |
| --- | --- | --- |
| **安全中心** | 病毒查杀、实时防护与防火墙、VBS/HVCI/BitLocker/LSA 基线、6 项家用加固清单、Defender 高级策略（ASR / 受控文件夹 / 排除项审计）、近 30 天拦截事件与持久化审计、可选多引擎只读查杀（默认关闭） | 读取无需提权；系统级修改仅限安装版经 Helper 备份并可回滚 |
| **清理与整理** | **102 条精选规则**（内置 + ECDSA P-256 离线签名规则包）、通俗解释卡与一键排除、系统缓存评估清理、空目录与失效快捷方式整理 | 扫描 → 方案 → 一次性审批 → 句柄复核；30 天隔离区 / 回收站 |
| **空间分析** | 只读 Treemap 空间地图、扩展名占比、大文件清理、三级哈希重复文件（`XxHash3` + `SHA-256`）、感知哈希相似图片、**磁盘空间变化追踪**（30 份/5 MB 快照对比）、**应用空间占用关联** | 全程只读扫描；删除仅移入回收站，重复文件每组至少保留 1 份 |
| **软件与运行库** | 三段标签：已安装软件（支持真实图标与清单导出）、WinGet 软件更新（支持忽略版本与运行中提示）、微软官方运行库与依赖中心（绝不下载散装 DLL）、僵尸卸载项与残留差异 | 软件卸载始终保持普通权限；WinGet 动作经确认且零静默同意 |
| **工具箱（7 标签）** | DLL/PE 依赖与签名只读分析、Windows 白名单修复箱、文件占用定位（Restart Manager）、`.reg` 只读预览、流式哈希校验与 BYOK DPAPI 信誉查询、异步 PATH 诊断清理（差异预览与 50 份轮换备份）、结构化 Hosts 备份编辑器 | 危险状态（无权限 / 网络 / 未挂载 / 未展开变量）默认保留 |
| **网络诊断** | 默认离线读取网卡 / 代理 / Hosts / 活动连接；按需发起分层连通性排查、Wi-Fi / Traceroute 诊断、防火墙规则审计；DNS 刷新与代理关闭/恢复 | 代理恢复具备 5 字段外部修改冲突检测 |
| **硬件与电源** | 免驱动读取 CPU / 内存 / 主板 / 显卡 / 电池健康与电源趋势；安装版按需只读提权读取 S.M.A.R.T. / NVMe 健康日志 | 零第三方内核驱动，支持导出脱敏报告 |
| **更多守护** | 统一恢复中心、残留治理、用户态弹窗守护（默认仅记录）、5 类资源管理器右键菜单可逆禁用（`LegacyDisable`）、第三方服务治理（仅禁用、硬锁核心系统服务）、7 大场景诊断向导、开发者环境中心（10 种工具链 / WSL / Docker / 11 类构建缓存） | 均遵循最小权限与备份优先原则 |
| **加速与启动项** | 优雅关闭后台程序组（含进程详情）与端口温和关闭；当前用户 / 系统级启动项管理；**开机耗时历史趋势** | 启动项均支持随时恢复 |

---

## 📦 下载与版本选择

可直接从 **[Microsoft Store](https://apps.microsoft.com/detail/9N115CJ0V05T)** 安装，或前往 **[GitHub Releases (v0.6.0)](https://github.com/web-casa/openPCManager/releases/tag/v0.6.0)** 下载对应安装包，系统要求 **Windows 10 2004（19041）/ Windows 11 及更高版本**。

| 版本 | 文件名 / 渠道 | `OpenPCManager.Helper.exe` | 适用场景 |
| --- | --- | :---: | --- |
| **安装版（推荐）** | `*-win-x64-setup.exe`（`57.0 MB`）<br>`*-win-arm64-setup.exe`（`51.5 MB`） | ✅ 包含（按需隔离提权） | 需处理全机启动项、系统右键菜单、PATH/Hosts、Defender 策略等可回滚修改 |
| **便携版** | `*-win-x64-portable.zip`（`77.9 MB`）<br>`*-win-arm64-portable.zip`（`73.0 MB`） | ❌ 不包含（纯用户态） | 免安装随身使用，系统级设置保持只读 |
| **框架依赖版（`-fd`）** | `*-fd-setup.exe`（`13.8 MB`）/ `*-fd-portable.zip`（`16.1 MB`） | 随安装/便携形态 | 本机已安装 `.NET 11 Desktop Runtime`，追求极小体积 |
| **Microsoft Store（MSIX）** | `53660AlanM.openpcmanager`（Store ID [`9N115CJ0V05T`](https://apps.microsoft.com/detail/9N115CJ0V05T)） | ❌ 不包含（商店合规） | 由微软官方签名并自动更新，隐藏外部更新检查（见 [packaging/msix/README.md](packaging/msix/README.md)） |
| **WinGet 清单** | `WebCasa.openPCManager`（见 [packaging/winget/](packaging/winget/)） | 同安装版 | 已回填 `v0.6.0` 官方安装包 SHA256 |

### 校验文件完整性（PowerShell）

> 直连下载版目前暂未申请商业代码签名，Windows SmartScreen 可能提示“未知发布者”。请仅从本仓库官方 Releases 下载，并对照 `SHA256SUMS.txt` 校验：

```powershell
Get-FileHash .\openPCManager-0.6.0-win-x64-setup.exe -Algorithm SHA256
# 对照 Release 中 SHA256SUMS.txt 对应行确认一致
```

---

## 💻 只读命令行 `pcctl` 与本地 MCP 服务

随应用附带的 `pcctl.exe` 输出脱敏 JSON（默认隐藏用户名与完整路径），提供 **只读检查与方案建议**，永不能直接批准、修改设置或删除文件：

```powershell
pcctl scan
pcctl clean inspect --scan-id <扫描编号> --candidate-id <项目编号>
pcctl plan --scan-id <扫描编号> --free-gb 20
pcctl health
pcctl network
pcctl hardware
pcctl audit
```

### 接入本地只读 MCP（16 个工具）

支持直接通过本地 `stdio` 接入 AI 客户端（见 [docs/mcp.md](docs/mcp.md) 与 [docs/schema/pcctl.schema.json](docs/schema/pcctl.schema.json)）：

```json
{
  "mcpServers": {
    "openpcmanager": {
      "command": "C:\\Program Files\\openPCManager\\pcctl.exe",
      "args": ["mcp"]
    }
  }
}
```

可用只读工具涵盖：`get_system_health`、`list_clean_rules`、`list_recent_scans`、`run_clean_scan`、`inspect_clean_candidate`、`propose_clean_plan`、`list_startup_items`、`list_installed_apps`、`get_network_status`、`get_hardware_health`、`get_defender_exclusions`、`get_firewall_summary`、`get_defender_events`、`get_persistence_audit`、`get_power_diagnostics`、`get_system_audit`。

---

## 🏗️ 架构分层与安全模型

```text
openPCManager/
├── src/OpenPCManager.App       # WPF 界面层（双外壳、9 套主题、托盘面板、56px 悬浮球、四语言 .resx）
├── src/OpenPCManager.Core      # 纯业务核心（规则、ApprovalGate、计划、快照、备份模型，跨平台可测）
├── src/OpenPCManager.Windows   # Windows 系统集成（文件扫描、Defender/WMI、网络、硬件、重启管理器）
├── src/OpenPCManager.Helper    # 独立隔离提权进程（仅随安装版分发，限定 Program Files 与受信命名管道）
├── src/OpenPCManager.Cli       # 只读命令行 pcctl 与 stdio MCP 服务器（16 个只读工具）
├── tests/OpenPCManager.Tests   # 1,186 项自动化单元测试与回归测试
├── website/ & website-fluent/  # openpcmanager.com 双语静态官网与资源
└── packaging/                  # Microsoft Store MSIX 模板与 WinGet 1.9.0 清单
```

### 统一安全操作闭环

```text
读取当前状态 → 生成变更/清理方案 → 展示差异与影响说明 → 用户一次性明确批准 (ApprovalGate)
     → 执行前复核文件句柄/当前值 → 备份并写后读回验真 → 执行操作 → 写入本地操作日志与恢复中心
```

---

## 🔧 从源码构建、测试与打包

### 环境要求

- Windows 10 2004（19041）或更高版本（`x64` / `ARM64`）
- [.NET SDK 11.0.101](global.json)
- 可选：[Inno Setup 6](https://jrsoftware.org/isinfo.php)（`ISCC.exe`，编译 `.exe` 安装程序）与 Windows SDK（`makeappx.exe`，打包 `.msixbundle`）
- 可选：Node.js 24（构建/校验 `website/` 静态官网）

### 常用命令

```powershell
# 克隆（含规则解析器子模块）
git clone --recurse-submodules https://github.com/web-casa/openPCManager.git
# 若已克隆但未初始化子模块：
git submodule update --init

# 还原、零警告编译与全量测试
dotnet restore OpenPCManager.slnx
dotnet build OpenPCManager.slnx -c Release --no-restore /warnaserror
dotnet test OpenPCManager.slnx -c Release --no-build

# 运行桌面端
dotnet run --project src/OpenPCManager.App

# 打包完整 8 包发布矩阵（x64/ARM64 × 安装版/便携版 × 自带运行时/fd）+ SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -Command "& { .\tools\publish.ps1 -Rid @('win-x64','win-arm64') -AppVersion 0.6.0 -IncludeInstallerStage -IncludeFrameworkDependent -PackageRelease }"

# 打包 Microsoft Store 双架构 MSIX（不含 Helper）
powershell -ExecutionPolicy Bypass -File tools/package-msix.ps1 -AppVersion 0.6.0

# 自动化 UI 冒烟测试（使用临时目录与虚拟数据）
powershell -ExecutionPolicy Bypass -File tools/ui-smoke.ps1 -Exe artifacts/win-x64/openPCManager.exe
```

<details>
<summary><strong>开发与截图调试参数（已安装版与商店版自动禁用覆盖参数）</strong></summary>

- `--shell Simple|Classic`：切换双外壳
- `--theme System|Light|Dark`：切换浅色 / 深色主题
- `--style sky-blue|clay|flat|ink|pixel|neon|aurora|botanical|riso`：指定内置主题风格
- `--lang en|zh-Hans|zh-Hant|de|pseudo`：指定界面语言
- `--page <名称>`：启动时直达指定页面（如 `Home`、`Security`、`Cleanup`、`Space`、`Startup`、`Diagnostics`、`Toolbox`、`History` 等）
- `--open palette|confirm|result|scan|preview|spacescan|largescan|dupscan|netprobe|netconn|hwstorage|hwbattery|boot|appstorage|tray|monitor`：直达子面板或弹窗
- `--mode Memory|Network|Game|Overview`：配合 `--open monitor` 指定悬浮球模式
- `--size 1280x800`：指定窗口尺寸
- `--scan-root <目录>`：限定扫描到 `%LocalAppData%\Temp` 下含 `.openpcmanager-test-root` 标记文件的隔离目录
- `--settings <文件>`：使用临时配置文件
- `--screenshot <png>`：离屏渲染窗口截图并自动退出

</details>

---

## 📚 文档与规范

- [更新日志（CHANGELOG.md）](CHANGELOG.md)
- [隐私政策（PRIVACY.md）](PRIVACY.md)
- [安全策略（SECURITY.md）](SECURITY.md)
- [第三方组件与开源鸣谢（THIRD-PARTY-NOTICES.md）](THIRD-PARTY-NOTICES.md)
- [MCP 接入说明（docs/mcp.md）](docs/mcp.md) · [规则审核记录（docs/rules.md）](docs/rules.md) · [主题包开发指南（docs/theming-guide.md）](docs/theming-guide.md)
- [规则包生产密钥指南（docs/rulepack-production-keys.md）](docs/rulepack-production-keys.md) · [多波次路线图（docs/roadmap.md）](docs/roadmap.md)

---

## 📄 开源协议与署名

- 本项目由 **[WebCasa（web.casa）](https://web.casa)** 开发维护，官网：**[openpcmanager.com](https://openpcmanager.com)**。
- 主项目采用 **[GPL-3.0-or-later](LICENSE)** 协议开源；嵌入改编的 Winapp2 规则数据遵循 CC-BY-SA-4.0，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
- OpenPCManager 为独立开源项目，与 Microsoft 及 Microsoft PC Manager 无关联。Windows 是 Microsoft 的商标。
