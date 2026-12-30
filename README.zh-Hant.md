<div align="center">

<img src="website/public/assets/icon-192.png" alt="OpenPCManager Logo" width="96" height="96" />

# OpenPCManager（開放電腦管家）

**透明、輕量、預設離線、可追溯、盡可能可復原的開源 Windows 電腦管家**

[English](README.md) · [简体中文](README.zh-Hans.md) · **繁體中文** · [Deutsch](README.de.md)

[![Release v0.6.0](https://img.shields.io/github/v/release/web-casa/openPCManager?color=1769D2&label=Release)](https://github.com/web-casa/openPCManager/releases/tag/v0.6.0)
[![CI](https://img.shields.io/github/actions/workflow/status/web-casa/openPCManager/ci.yml?branch=main&label=CI)](https://github.com/web-casa/openPCManager/actions/workflows/ci.yml)
[![License: GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Windows-10%202004%2B%20%7C%2011%20(x64%20%2F%20ARM64)-0078D4)](https://github.com/web-casa/openPCManager/releases/latest)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4)](global.json)
[![Website](https://img.shields.io/badge/Website-openpcmanager.com-0EA5E9)](https://openpcmanager.com)
[![Microsoft Store](https://img.shields.io/badge/Microsoft%20Store-%E5%8F%96%E5%BE%97-0078D4)](https://apps.microsoft.com/detail/9N115CJ0V05T)

[產品截圖](#-產品介面一覽) · [核心能力](#-核心能力全景) · [下載安裝](#-下載與版本選擇) · [CLI 與 MCP](#-唯讀命令列-pcctl-與本機-mcp-服務) · [安全架構](#-架構分層與安全模型) · [原始碼建置](#-從原始碼建置測試與封裝)

<br />

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/hero-classic-dark.png" />
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/hero-classic-light.png" />
  <img src="docs/screenshots/hero-classic-light.png" alt="OpenPCManager 經典版首頁" width="100%" />
</picture>

<sub>自動適配 GitHub 淺色 / 深色模式 · 原生支援 <strong>x64</strong> 與 <strong>ARM64</strong> · English / 简体中文 / 繁體中文 / Deutsch</sub>

</div>

---

## ✨ 產品定位與克制原則

**OpenPCManager（開放電腦管家）** 由 [WebCasa（web.casa）](https://web.casa) 出品，基於 `C# / .NET 11 / WPF / WPF-UI` 建置。我們堅持把「克制、透明、可復原」放在第一位：

| 指標 | 實測表現 |
| --- | --- |
| **執行時期記憶體（Windows 10 2004 x64）** | 經典版首頁閒置 **`76.7 MB`** · 系統匣 + 懸浮球 **`21.1 MB`**（`WorkingSetPrivate`） |
| **執行時期記憶體（Windows 11 ARM64）** | 經典版首頁閒置 **`96.7 MB`** · 系統匣 + 懸浮球 **`19.2 MB`**（`WorkingSetPrivate`） |
| **安裝檔體積（v0.6.0）** | 自帶執行環境：`x64` `57.0 MB` / `ARM64` `51.5 MB` · 框架相依（`-fd`）：**`13.8 MB`** |
| **預設網路行為** | **零背景對外連線**、零遙測、零廣告、無須登入 |
| **系統侵入度** | **零第三方核心驅動程式**（硬體監測免驅動，絕不綑綁 `WinRing0`） |
| **自動化驗證** | **`1,186 / 1,186`** 單元測試通過 · 已完成 Win11 `26100` 與 Win10 `2004 (19041)` x64 實機驗收 |

### 我們絕不做的事

- ❌ 不做風險不可控的通用登錄檔垃圾清理
- ❌ 不做強行終止處理程序、造成卡頓的「一鍵釋放記憶體」
- ❌ 不做預設上傳檔案至雲端、不綑綁推廣或彈窗廣告
- ❌ 不做強制常駐背景（系統匣與懸浮球均按需開啟）
- ❌ 不做自動關閉 Windows Update 或無差別驅動程式更新

---

## 📸 產品介面一覽

> 以下截圖均透過應用程式離屏渲染與隔離測試資料夾產生，不含任何真實使用者隱私資訊。（功能截圖以簡體中文介面呈現，軟體內已完整提供繁體中文、簡體中文、英文與德文四語翻譯。）

### 1. 經典與簡約雙介面 · 淺色 / 深色模式

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/simple-home-light.png" alt="簡約版首頁" width="100%" /><br />
      <sub><strong>簡約版首頁</strong> · 清晰直覺，聚焦磁碟剩餘空間與核心入口</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/hero-classic-dark.png" alt="經典版深色模式" width="100%" /><br />
      <sub><strong>經典版深色模式</strong> · 頂部大圖示導覽與夜間護眼配色</sub>
    </td>
  </tr>
</table>

### 2. 安全中心（六宮格 Bento）與透明安全清理

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/security-hub.png" alt="安全中心六宮格" width="100%" /><br />
      <sub><strong>安全中心</strong> · 狀態總覽 + 6 大下鑽模組（掃描、防護、基準、強化、ASR、稽核）</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/cleanup-explain.png" alt="透明安全清理" width="100%" /><br />
      <sub><strong>透明清理說明</strong> · 標明清理原因、復原方式、絕不影響項目與 <code>pcctl</code> 複核命令</sub>
    </td>
  </tr>
</table>

### 3. 空間分析 Treemap 與開機耗時趨勢

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/space-treemap.png" alt="空間分析 Treemap" width="100%" /><br />
      <sub><strong>唯讀空間地圖</strong> · 略過符號連結與雲端佔位檔案，自動硬連結去重</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/boot-trend.png" alt="開機耗時變化趨勢" width="100%" /><br />
      <sub><strong>開機耗時趨勢</strong> · 區分冷開機口徑，標準使用者自動回退唯讀系統事件估算</sub>
    </td>
  </tr>
</table>

### 4. 問題診斷精靈 · 診斷與修復工具箱 · 統一復原中心

<table>
  <tr>
    <td width="33%" align="center">
      <img src="docs/screenshots/diagnostics-wizard.png" alt="問題診斷精靈" width="100%" /><br />
      <sub><strong>7 大故障診斷精靈</strong><br />匯出 HTML / Markdown / JSON 脫敏報告</sub>
    </td>
    <td width="33%" align="center">
      <img src="docs/screenshots/toolbox-hub.png" alt="診斷與修復工具箱" width="100%" /><br />
      <sub><strong>7 分頁工程工具箱</strong><br />PE 相依、檔案鎖定、PATH、Hosts、雜湊校驗</sub>
    </td>
    <td width="33%" align="center">
      <img src="docs/screenshots/recovery-center.png" alt="統一復原中心" width="100%" /><br />
      <sub><strong>統一復原中心</strong><br />集中檢視隔離區、系統備份與操作記錄</sub>
    </td>
  </tr>
</table>

### 5. 9 套內建主題風格與外部主題包

<p align="center">
  <img src="docs/screenshots/themes-showcase.png" alt="主題風格展示" width="100%" /><br />
  <sub>內建 <strong>晴空蔚藍</strong>、<strong>軟陶小屋</strong>、<strong>純色極簡</strong>、<strong>水墨丹青</strong>、<strong>像素時光</strong>、<strong>霓虹夜行</strong>、<strong>極光玻璃</strong>、<strong>植物手札</strong>、<strong>孔版海報</strong>，並支援安全外部主題包（見 <a href="docs/theming-guide.md">docs/theming-guide.md</a>）</sub>
</p>

### 6. 系統匣快捷面板與 56px 四模式桌面懸浮球

<p align="center">
  <img src="docs/screenshots/desktop-widgets.png" alt="系統匣面板與桌面懸浮球" width="100%" /><br />
  <sub>右下角系統匣快捷面板（3×2 快捷操作 + 即時儀表條 + 上次開機耗時）與預設關閉、按需開啟的 56px 圓形懸浮球（支援滑鼠滾輪切換模式）</sub>
</p>

---

## 🧩 核心能力全景

| 模組 | 核心功能 | 權限與可逆性 |
| --- | --- | --- |
| **安全中心** | 病毒掃描、即時防護與防火牆、VBS/HVCI/BitLocker/LSA 基準、6 項家用強化清單、Defender 進階原則（ASR / 受控資料夾 / 排除項目稽核）、近 30 天攔截事件與持久化稽核、可選多引擎唯讀掃描（預設關閉） | 讀取無須提權；系統層修改僅限安裝版經 Helper 備份並可回滾 |
| **清理與整理** | **102 條精選規則**（內建 + ECDSA P-256 離線簽章規則包）、白話解釋卡與一鍵排除、系統快取評估清理、空資料夾與失效捷徑整理 | 掃描 → 方案 → 一次性核准 → 控制代碼複核；30 天隔離區 / 資源回收筒 |
| **空間分析** | 唯讀 Treemap 空間地圖、副檔名佔比、大型檔案清理、三級雜湊重複檔案（`XxHash3` + `SHA-256`）、感知雜湊相似圖片、**磁碟空間變化追蹤**（30 份/5 MB 快照對比）、**應用程式空間佔用關聯** | 全程唯讀掃描；刪除僅移至資源回收筒，重複檔案每組至少保留 1 份 |
| **軟體與執行階段** | 三段分頁：已安裝軟體（支援真實圖示與清單匯出）、WinGet 軟體更新（支援忽略版本與執行中提示）、微軟官方執行階段與相依中心（絕不下載散裝 DLL）、殭屍解除安裝項與殘留差異 | 軟體解除安裝始終保持一般權限；WinGet 動作經確認且零靜默同意 |
| **工具箱（7 分頁）** | DLL/PE 相依分析與簽章唯讀檢查、Windows 白名單修復箱、檔案鎖定定位（Restart Manager）、`.reg` 唯讀預覽、串流雜湊校驗與 BYOK DPAPI 信譽查詢、非同步 PATH 診斷清理（差異預覽與 50 份輪換備份）、結構化 Hosts 備份編輯器 | 風險狀態（無權限 / 網路 / 未掛載 / 未展開變數）預設保留 |
| **網路診斷** | 預設離線讀取網路卡 / 代理伺服器 / Hosts / 作用中連線；按需發起分層連通性排查、Wi-Fi / Traceroute 診斷、防火牆規則稽核；DNS 快取清除與代理關閉/復原 | 代理復原具備 5 欄位外部修改衝突偵測 |
| **硬體與電源** | 免驅動讀取 CPU / 記憶體 / 主機板 / 顯示卡 / 電池健康與電源趨勢；安裝版按需唯讀提權讀取 S.M.A.R.T. / NVMe 健康記錄 | 零第三方核心驅動程式，支援匯出脫敏報告 |
| **更多守護** | 統一復原中心、殘留管理、使用者模式彈窗守護（預設僅記錄）、5 類檔案總管右鍵選單可逆停用（`LegacyDisable`）、第三方服務管理（僅停用、硬鎖核心系統服務）、7 大情境診斷精靈、開發者環境中心（10 種工具鏈 / WSL / Docker / 11 類建置快取） | 均遵循最小權限與備份優先原則 |
| **加速與啟動項** | 優雅關閉背景程式群組（含處理程序詳情）與連接埠溫和關閉；目前使用者 / 系統層啟動項管理；**開機耗時歷史趨勢** | 啟動項均支援隨時復原 |

---

## 📦 下載與版本選擇

可直接從 **[Microsoft Store](https://apps.microsoft.com/detail/9N115CJ0V05T)** 安裝，或前往 **[GitHub Releases (v0.6.0)](https://github.com/web-casa/openPCManager/releases/tag/v0.6.0)** 下載對應安裝檔，系統需求為 **Windows 10 2004（19041）/ Windows 11 及更高版本**。

| 版本 | 檔案名稱 / 管道 | `OpenPCManager.Helper.exe` | 適用情境 |
| --- | --- | :---: | --- |
| **安裝版（推薦）** | `*-win-x64-setup.exe`（`57.0 MB`）<br>`*-win-arm64-setup.exe`（`51.5 MB`） | ✅ 包含（按需隔離提權） | 需處理全機啟動項、系統右鍵選單、PATH/Hosts、Defender 原則等可回滾修改 |
| **可攜版** | `*-win-x64-portable.zip`（`77.9 MB`）<br>`*-win-arm64-portable.zip`（`73.0 MB`） | ❌ 不包含（純使用者模式） | 免安裝隨身使用，系統層設定保持唯讀 |
| **框架相依版（`-fd`）** | `*-fd-setup.exe`（`13.8 MB`）/ `*-fd-portable.zip`（`16.1 MB`） | 隨安裝/可攜形態 | 本機已安裝 `.NET 11 Desktop Runtime`，追求極小體積 |
| **Microsoft Store（MSIX）** | `53660AlanM.openpcmanager`（Store ID [`9N115CJ0V05T`](https://apps.microsoft.com/detail/9N115CJ0V05T)） | ❌ 不包含（商店合規） | 由微軟官方簽章並自動更新，隱藏外部更新檢查（見 [packaging/msix/README.md](packaging/msix/README.md)） |
| **WinGet 清單** | `WebCasa.openPCManager`（見 [packaging/winget/](packaging/winget/)） | 同安裝版 | 已回填 `v0.6.0` 官方安裝檔 SHA256 |

### 驗證檔案完整性（PowerShell）

> 直接下載版目前暫未申請商業程式碼簽章，Windows SmartScreen 可能提示「未知的發行者」。請僅從本儲存庫官方 Releases 下載，並對照 `SHA256SUMS.txt` 驗證：

```powershell
Get-FileHash .\openPCManager-0.6.0-win-x64-setup.exe -Algorithm SHA256
# 對照 Release 中 SHA256SUMS.txt 對應行確認一致
```

---

## 💻 唯讀命令列 `pcctl` 與本機 MCP 服務

隨應用程式附帶的 `pcctl.exe` 輸出脫敏 JSON（預設隱藏使用者名稱與完整路徑），提供 **唯讀檢查與方案建議**，絕不能直接核准、修改設定或刪除檔案：

```powershell
pcctl scan
pcctl clean inspect --scan-id <掃描編號> --candidate-id <項目編號>
pcctl plan --scan-id <掃描編號> --free-gb 20
pcctl health
pcctl network
pcctl hardware
pcctl audit
```

### 接入本機唯讀 MCP（16 個工具）

支援直接透過本機 `stdio` 接入 AI 用戶端（見 [docs/mcp.md](docs/mcp.md) 與 [docs/schema/pcctl.schema.json](docs/schema/pcctl.schema.json)）：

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

可用唯讀工具涵蓋：`get_system_health`、`list_clean_rules`、`list_recent_scans`、`run_clean_scan`、`inspect_clean_candidate`、`propose_clean_plan`、`list_startup_items`、`list_installed_apps`、`get_network_status`、`get_hardware_health`、`get_defender_exclusions`、`get_firewall_summary`、`get_defender_events`、`get_persistence_audit`、`get_power_diagnostics`、`get_system_audit`。

---

## 🏗️ 架構分層與安全模型

```text
openPCManager/
├── src/OpenPCManager.App       # WPF 介面層（雙介面、9 套主題、系統匣面板、56px 懸浮球、四語 .resx）
├── src/OpenPCManager.Core      # 純業務核心（規則、ApprovalGate、計畫、快照、備份模型，跨平台可測）
├── src/OpenPCManager.Windows   # Windows 系統整合（檔案掃描、Defender/WMI、網路、硬體、Restart Manager）
├── src/OpenPCManager.Helper    # 獨立隔離提權程序（僅隨安裝版分發，限定 Program Files 與受信任命名管道）
├── src/OpenPCManager.Cli       # 唯讀命令列 pcctl 與 stdio MCP 伺服器（16 個唯讀工具）
├── tests/OpenPCManager.Tests   # 1,186 項自動化單元測試與回歸測試
├── website/ & website-fluent/  # openpcmanager.com 雙語靜態官網與資源
└── packaging/                  # Microsoft Store MSIX 範本與 WinGet 1.9.0 清單
```

### 統一安全操作閉環

```text
讀取目前狀態 → 產生變更/清理方案 → 顯示差異與影響說明 → 使用者一次性明確核准 (ApprovalGate)
     → 執行前複核檔案控制代碼/目前值 → 備份並寫後讀回驗證 → 執行操作 → 寫入本機操作記錄與復原中心
```

---

## 🔧 從原始碼建置、測試與封裝

### 環境需求

- Windows 10 2004（19041）或更高版本（`x64` / `ARM64`）
- [.NET SDK 11.0.101](global.json)
- 選用：[Inno Setup 6](https://jrsoftware.org/isinfo.php)（`ISCC.exe`，編譯 `.exe` 安裝程式）與 Windows SDK（`makeappx.exe`，封裝 `.msixbundle`）
- 選用：Node.js 24（建置/驗證 `website/` 靜態官網）

### 常用命令

```powershell
# 複製儲存庫（含規則剖析器子模組）
git clone --recurse-submodules https://github.com/web-casa/openPCManager.git
# 若已複製但尚未初始化子模組：
git submodule update --init

# 還原、零警告編譯與全量測試
dotnet restore OpenPCManager.slnx
dotnet build OpenPCManager.slnx -c Release --no-restore /warnaserror
dotnet test OpenPCManager.slnx -c Release --no-build

# 執行桌面端應用程式
dotnet run --project src/OpenPCManager.App

# 封裝完整 8 包發佈矩陣（x64/ARM64 × 安裝版/可攜版 × 自帶執行環境/fd）+ SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -Command "& { .\tools\publish.ps1 -Rid @('win-x64','win-arm64') -AppVersion 0.6.0 -IncludeInstallerStage -IncludeFrameworkDependent -PackageRelease }"

# 封裝 Microsoft Store 雙架構 MSIX（不含 Helper）
powershell -ExecutionPolicy Bypass -File tools/package-msix.ps1 -AppVersion 0.6.0

# 自動化 UI 冒煙測試（使用暫存資料夾與虛擬資料）
powershell -ExecutionPolicy Bypass -File tools/ui-smoke.ps1 -Exe artifacts/win-x64/openPCManager.exe
```

<details>
<summary><strong>開發與截圖偵錯參數（已安裝版與商店版自動停用覆寫參數）</strong></summary>

- `--shell Simple|Classic`：切換雙介面
- `--theme System|Light|Dark`：切換淺色 / 深色主題
- `--style sky-blue|clay|flat|ink|pixel|neon|aurora|botanical|riso`：指定內建主題風格
- `--lang en|zh-Hans|zh-Hant|de|pseudo`：指定介面語言
- `--page <名稱>`：啟動時直達指定頁面（如 `Home`、`Security`、`Cleanup`、`Space`、`Startup`、`Diagnostics`、`Toolbox`、`History` 等）
- `--open palette|confirm|result|scan|preview|spacescan|largescan|dupscan|netprobe|netconn|hwstorage|hwbattery|boot|appstorage|tray|monitor`：直達子面板或彈窗
- `--mode Memory|Network|Game|Overview`：配合 `--open monitor` 指定懸浮球模式
- `--size 1280x800`：指定視窗尺寸
- `--scan-root <資料夾>`：限定掃描至 `%LocalAppData%\Temp` 下含 `.openpcmanager-test-root` 標記檔的隔離資料夾
- `--settings <檔案>`：使用暫存設定檔
- `--screenshot <png>`：離屏渲染視窗截圖並自動結束

</details>

---

## 📚 文件與規範

- [更新記錄（CHANGELOG.md）](CHANGELOG.md)
- [隱私權政策（PRIVACY.md）](PRIVACY.md)
- [安全性原則（SECURITY.md）](SECURITY.md)
- [第三方元件與開源鳴謝（THIRD-PARTY-NOTICES.md）](THIRD-PARTY-NOTICES.md)
- [MCP 接入說明（docs/mcp.md）](docs/mcp.md) · [規則審核記錄（docs/rules.md）](docs/rules.md) · [主題包開發指南（docs/theming-guide.md）](docs/theming-guide.md)
- [規則包正式金鑰指南（docs/rulepack-production-keys.md）](docs/rulepack-production-keys.md) · [多波次路線圖（docs/roadmap.md）](docs/roadmap.md)

---

## 📄 開源授權與署名

- 本專案由 **[WebCasa（web.casa）](https://web.casa)** 開發維護，官方網站：**[openpcmanager.com](https://openpcmanager.com)**。
- 主專案採用 **[GPL-3.0-or-later](LICENSE)** 授權條款開源；嵌入改編的 Winapp2 規則資料遵循 CC-BY-SA-4.0，詳見 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
- OpenPCManager 為獨立開源專案，與 Microsoft 及 Microsoft PC Manager 無關聯。Windows 是 Microsoft 的商標。
