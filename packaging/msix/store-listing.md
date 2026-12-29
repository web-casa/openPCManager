# Microsoft Store 上架文案与审核提交稿（Partner Center）

适用应用：**OpenPCManager（开放电脑管家）** · Store ID: `9N115CJ0V05T` · PFN: `53660AlanM.openpcmanager_909n0052ampem`

---

## 1. 基础信息与链接（Partner Center → Properties / Packages）

| 字段 | 填写内容 |
| --- | --- |
| **Package/Identity/Name** | `53660AlanM.openpcmanager` |
| **Package/Identity/Publisher** | `CN=84AC3716-04E0-4D67-8951-0D3E51674CA0` |
| **PublisherDisplayName** | `AlanM.` |
| **Category（分类）** | `Utilities & tools`（实用工具） |
| **Subcategory（子分类）** | `System`（系统） / 可留空 |
| **Pricing（定价）** | `Free`（免费，无内购、无广告） |
| **Minimum OS** | Windows 10 version 2004 (`10.0.19041.0`) |
| **Architectures** | `x64`, `ARM64`（由 `OpenPCManager-0.6.0.msixbundle` 一次上传） |
| **Supported Languages** | 简体中文 (`zh-CN`)、English (`en-US`)、繁體中文 (`zh-TW`)、Deutsch (`de-DE`) |
| **Website（产品官网）** | `https://openpcmanager.com` |
| **Support Contact / URL** | `https://github.com/web-casa/openPCManager/issues` |
| **Privacy Policy URL（必填）** | `https://github.com/web-casa/openPCManager/blob/main/PRIVACY.md` |
| **Age Rating（年龄分级）** | `3+` / `Everyone`（无暴力、无社交、无内购、无广告） |

---

## 2. 简体中文商店页（`zh-CN`）

### 产品名称（Product name）
```text
开放电脑管家
```

### 简短说明（Short description，≤ 100 字符）
```text
开源、轻量、默认离线的 Windows 电脑管家：透明清理、空间分析、安全体检、启动项与硬件监测，零广告零遥测。
```

### 完整描述（Description）
```text
开放电脑管家（OpenPCManager）是一款由 WebCasa 出品的开源 Windows 10/11 电脑维护工具（GPL-3.0-or-later），坚持“透明、轻量、默认离线、尽可能可恢复”的产品原则——没有广告、没有强制登录、没有捆绑驱动，也不做风险不可控的通用注册表垃圾清理或强杀进程式“一键释放内存”。

【核心亮点】
• 透明安全清理（102 条精选规则）：扫描 → 方案 → 一次性确认 → 句柄复核，每一项都会清楚说明“为什么可以清理、如何恢复、绝不会影响哪些数据”，并支持一键排除与 30 天隔离区恢复。
• 空间分析与磁盘追踪：只读 Treemap 空间地图、扩展名占比、大文件、三级哈希重复文件、相似图片去重、磁盘空间变化快照对比与应用占用关联（删除仅移入回收站，重复文件每组至少保留 1 份）。
• 安全中心与只读审计：六宫格 Bento 布局集中查看 Microsoft Defender 状态、防火墙与系统基线、家用加固清单、ASR / 受控文件夹策略、近 30 天拦截事件与持久化审计。
• 问题诊断向导与工程工具箱：涵盖开机慢、C 盘满、网络异常、软件打不开、文件被占用、卡顿与续航下降 7 大场景（可导出脱敏 HTML / Markdown / JSON 报告），并提供 DLL/PE 依赖只读分析、文件占用定位、.reg 预览、哈希校验、PATH 诊断等工具。
• 免驱动硬件与启动趋势：零第三方内核驱动读取 CPU / 内存 / 主板 / 显卡 / 电池健康，以及按口径区分的开机耗时历史趋势。
• 经典与简约双外壳 + 9 套主题 + 桌面小工具：支持浅色 / 深色模式与 9 套内置主题风格（晴空蔚蓝、软陶小屋、水墨丹青、极光玻璃、霓虹夜色等），附带托盘快捷面板与默认关闭、按需开启的 56px 四模式圆形悬浮球。
• 本地只读 CLI 与 MCP：内置 pcctl 与 16 个严格只读本地 stdio MCP 工具。

【Microsoft Store 版说明】
商店版为纯用户态运行，不包含提权辅助组件（OpenPCManager.Helper.exe），系统级设置保持只读展示；软件更新统一由 Microsoft Store 管理，界面内自动隐藏外部更新检查入口。
```

### 产品特性要点（Product features，每条 ≤ 200 字符）
```text
1. 102 条精选清理规则，附通俗清理原因、恢复方式与“绝不会影响”说明
2. 只读 Treemap 空间地图、大文件、三级哈希重复文件与相似图片整理（仅移入回收站）
3. 磁盘空间变化快照对比与应用空间占用关联分析
4. 六宫格安全中心：Defender 状态、防火墙、系统基线、ASR 与持久化只读审计
5. 7 大常见电脑故障诊断向导，支持导出脱敏 HTML / Markdown / JSON 报告
6. 免驱动硬件健康监控与开机耗时历史趋势（零第三方内核驱动）
7. 简约与经典双外壳、9 套主题风格、四语言界面、托盘面板与 56px 四模式悬浮球
8. 默认离线、零遥测、无广告、无账号登录，原生支持 x64 与 ARM64
```

### 搜索关键词（Search terms，最多 7 个，每个 ≤ 30 字符）
```text
电脑管家
磁盘清理
空间分析
启动项管理
硬件监控
重复文件
开源工具
```

### 本次更新说明（Release notes - `0.6.0`）
```text
v0.6.0 首个正式版本发布：
• 全新六宫格 Bento 安全中心、统一恢复中心与透明清理说明卡
• 新增磁盘空间变化追踪、应用占用关联、开机耗时趋势与 7 大故障诊断向导
• 新增开发者环境中心、软件更新与官方运行库中心、全局任务胶囊
• 内置 9 套完整主题风格与安全外部主题包框架
• 新增托盘快捷面板与 56px 四模式圆形悬浮球，深度优化运行时内存占用
• 最低系统版本下调至 Windows 10 2004（19041），原生支持 x64 与 ARM64
```

---

## 3. English Store Listing (`en-US`)

### Product name
```text
OpenPCManager
```

### Short description (≤ 100 chars)
```text
Lightweight, offline-first, open-source Windows PC manager for safe cleanup & diagnostics. No ads.
```

### Description
```text
OpenPCManager is an open-source Windows 10/11 PC utility by WebCasa (GPL-3.0-or-later) built around transparency, restraint, and recoverability. There are no ads, no forced sign-ins, no bundled kernel drivers, no risky registry "junk" cleaners, and no aggressive RAM-flush buttons.

KEY HIGHLIGHTS
• Transparent Safe Cleanup (102 curated rules): Scan → Plan → One-time confirmation → File-handle verification. Every rule explains why it can be cleaned, how it recovers, and what is never touched, with one-click exclusions and a 30-day quarantine.
• Space Analysis & Tracking: Read-only Treemap, extension breakdown, large files, 3-stage duplicate finder, similar images, disk space snapshot diffs, and app storage footprint (deletions go to the Recycle Bin and keep at least one copy per duplicate group).
• Security Center & Read-Only Audit: 6-card Bento hub summarizing Microsoft Defender status, firewall, VBS/HVCI/BitLocker/LSA baseline, home hardening checklist, ASR/CFA policy, 30-day events, and persistence audits.
• Diagnostic Wizard & Toolbox: 7 troubleshooting scenarios with sanitized HTML/Markdown/JSON report export, plus read-only DLL/PE dependency inspection, file-lock finder, .reg preview, streaming hash verifier, and PATH diagnostics.
• Driverless Hardware & Boot Trend: Zero third-party kernel drivers for CPU, RAM, motherboard, GPU, and battery health, plus boot duration history tracking.
• Dual Shells, 9 Themes & Desktop Widgets: Classic and Simple interfaces in Light/Dark modes across 9 built-in themes (Sky Blue, Clay House, Ink Wash, Aurora Glass, Neon Night, and more), a corner tray flyout, and an opt-in 56px 4-mode floating orb.
• Read-Only CLI & MCP: Ships pcctl and 16 strictly read-only local stdio MCP tools.

MICROSOFT STORE EDITION NOTE
The Store package runs strictly in user mode without OpenPCManager.Helper.exe. Machine-level system settings remain read-only, and updates are managed exclusively by the Microsoft Store (the built-in GitHub update check is automatically hidden).
```

### Product features (≤ 200 chars each)
```text
1. 102 curated cleanup rules explaining why items are safe, recovery method, and untouched data
2. Read-only space Treemap, large files, duplicate & similar-image finder (Recycle Bin only)
3. Disk space snapshot diffs and read-only app storage footprint association
4. 6-card Security Center with Defender, firewall, baseline, ASR, and persistence audit
5. 7-scenario PC Diagnostic Wizard exporting sanitized HTML, Markdown, and JSON reports
6. Driverless hardware health monitoring and boot time history trend (no kernel drivers)
7. Classic & Simple shells, 9 themes, 4 languages, tray flyout, and opt-in 56px floating orb
8. Offline-first, zero telemetry, zero ads, no account required; native x64 and ARM64
```

### Search terms (7 terms, ≤ 30 chars each)
```text
pc manager
disk cleanup
disk analyzer
duplicate finder
startup manager
hardware monitor
open source
```

### Release notes (`0.6.0`)
```text
v0.6.0 initial public Store release:
• Redesigned 6-card Bento Security Center, Unified Recovery Center, and plain-language cleanup explanations
• Added disk space snapshot tracking, app storage footprint, boot time trend, and 7-scenario Diagnostic Wizard
• Added Developer Environment Center, WinGet & official Runtimes hub, and global task status pill
• Included 9 built-in theme styles with safe external theme-pack support
• Added corner tray flyout and opt-in 56px 4-mode floating orb with deep memory optimization
• Lowered minimum OS baseline to Windows 10 2004 (19041) with native x64 & ARM64 support
```

---

## 4. Notes for Certification（审核员说明，直接复制到 Partner Center）

```text
OpenPCManager is an open-source, offline-first Windows desktop utility (GPL-3.0-or-later, https://github.com/web-casa/openPCManager).

1. Use of runFullTrust:
   OpenPCManager is a WPF (.NET 11) desktop bridge app that uses runFullTrust solely to perform local read-only system health/hardware/network/Defender diagnostics and user-approved cleanup inside the current user's folders (with Recycle Bin / quarantine safety checks).

2. Store Edition Compliance:
   - Strictly user-mode only: OpenPCManager.Helper.exe is NOT bundled in this MSIX package. Machine-level settings remain read-only.
   - Store-managed updates (Policy 10.2.3): When running as a packaged MSIX app, the external GitHub Release update checker is automatically hidden in Settings.
   - Zero kernel drivers, zero telemetry, zero ads, and no account or sign-in required.
   - Offline by default: No background outbound network connections are made unless the user manually triggers a diagnostic probe or clicks a link.

3. Suggested Test Steps for Reviewers:
   - Launch the app; no login is required.
   - Open "Security" and "Hardware" to verify read-only local health readouts.
   - Open "Cleanup" → scan to review safe cache explanations and confirm no files are deleted without explicit user confirmation.
```

---

## 5. 图片素材上传映射表（`packaging/msix/store-assets/`）

| Partner Center 上传位置 | 要求尺寸 | 对应文件 |
| --- | --- | --- |
| **Store logo（商店图标）** | `300×300` PNG | [StoreLogo-300x300.png](store-assets/promo/StoreLogo-300x300.png) |
| **2:3 Poster art（竖版海报，Win11 主卡片）** | `720×1080` PNG | [PosterArt-720x1080.png](store-assets/promo/PosterArt-720x1080.png) |
| **1:1 Box art（方形封面）** | `1080×1080` PNG | [BoxArt-1080x1080.png](store-assets/promo/BoxArt-1080x1080.png) |
| **16:9 Super hero art（顶部横幅）** | `1920×1080` PNG | [SuperHeroArt-1920x1080.png](store-assets/promo/SuperHeroArt-1920x1080.png) |
| **Desktop screenshots — `zh-CN`（6 张）** | `1920×1080` PNG | [screenshots-zh-CN/](store-assets/screenshots-zh-CN/) (`01-home.png` ~ `06-themes.png`) |
| **Desktop screenshots — `en-US`（6 张）** | `1920×1080` PNG | [screenshots-en-US/](store-assets/screenshots-en-US/) (`01-home.png` ~ `06-themes.png`) |

> **说明**：商店包上传文件位于本地 `artifacts/msix-store/OpenPCManager-0.6.0.msixbundle`（已通过 CI `MSIX-SHA256SUMS.txt` 校验），同时也在 GitHub Release [`v0.6.0`](https://github.com/web-casa/openPCManager/releases/tag/v0.6.0) 公开提供下载。
