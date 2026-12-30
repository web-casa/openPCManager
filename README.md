<div align="center">

<img src="website/public/assets/icon-192.png" alt="OpenPCManager Logo" width="96" height="96" />

# OpenPCManager

**A transparent, lightweight, offline-first, traceable, and recoverable open-source Windows PC manager.**

**English** · [简体中文](README.zh-Hans.md) · [繁體中文](README.zh-Hant.md) · [Deutsch](README.de.md)

[![Release v0.6.0](https://img.shields.io/github/v/release/web-casa/openPCManager?color=1769D2&label=Release)](https://github.com/web-casa/openPCManager/releases/tag/v0.6.0)
[![CI](https://img.shields.io/github/actions/workflow/status/web-casa/openPCManager/ci.yml?branch=main&label=CI)](https://github.com/web-casa/openPCManager/actions/workflows/ci.yml)
[![License: GPL-3.0-or-later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Windows-10%202004%2B%20%7C%2011%20(x64%20%2F%20ARM64)-0078D4)](https://github.com/web-casa/openPCManager/releases/latest)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4)](global.json)
[![Website](https://img.shields.io/badge/Website-openpcmanager.com-0EA5E9)](https://openpcmanager.com/en/)
[![Microsoft Store](https://img.shields.io/badge/Microsoft%20Store-Get%20it-0078D4)](https://apps.microsoft.com/detail/9N115CJ0V05T)

[Screenshots](#-screenshots) · [Features](#-feature-overview) · [Download](#-download--editions) · [CLI & MCP](#-read-only-pcctl-cli--local-mcp-server) · [Architecture](#-architecture--safety-model) · [Build](#-build-test--package)

<br />

<img src="docs/screenshots/hero-classic-en.png" alt="OpenPCManager Classic Home (English)" width="100%" />

<sub>Native <strong>x64</strong> &amp; <strong>ARM64</strong> · English / 简体中文 / 繁體中文 / Deutsch · Light &amp; Dark modes</sub>

</div>

---

## ✨ Philosophy & Footprint

**OpenPCManager** is built by [WebCasa (web.casa)](https://web.casa) using `C# / .NET 11 / WPF / WPF-UI`. It puts restraint, transparency, and recoverability first:

| Metric | Measured Result |
| --- | --- |
| **Runtime Memory (Windows 10 2004 x64)** | Classic Home idle: **`76.7 MB`** · Tray + Floating Orb: **`21.1 MB`** (`WorkingSetPrivate`) |
| **Runtime Memory (Windows 11 ARM64)** | Classic Home idle: **`96.7 MB`** · Tray + Floating Orb: **`19.2 MB`** (`WorkingSetPrivate`) |
| **Installer Size (v0.6.0)** | Self-contained: `x64` `57.0 MB` / `ARM64` `51.5 MB` · Framework-dependent (`-fd`): **`13.8 MB`** |
| **Default Network Behavior** | **Zero background outbound requests**, zero telemetry, zero ads, no account required |
| **Kernel Drivers** | **None** — driverless hardware monitoring (never bundles `WinRing0`) |
| **Verification** | **`1,186 / 1,186`** unit tests passing · Real-machine x64 acceptance on Win11 `26100` & Win10 `2004 (19041)` |

### What We Intentionally Refuse to Do

- ❌ Generic risky registry "junk" cleaners
- ❌ Aggressive RAM-flushing buttons that hurt responsiveness
- ❌ Default cloud file uploads, bundled adware, or popups
- ❌ Forced background residency (tray & floating orb are strictly opt-in)
- ❌ Automatically disabling Windows Update or pushing indiscriminate driver updates

---

## 📸 Screenshots

> All screenshots below are rendered with sanitized fixture data — no personal machine data is exposed. (UI text shown in `zh-Hans` on feature shots; English, Traditional Chinese, and German UI are translated across all 4 languages.)

### 1. Classic & Simple Shells · Light / Dark Modes

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/simple-home-light.png" alt="Simple Shell Home" width="100%" /><br />
      <sub><strong>Simple Shell</strong> · Clean dashboard focused on free disk space &amp; quick tasks</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/hero-classic-dark.png" alt="Classic Shell Dark Mode" width="100%" /><br />
      <sub><strong>Classic Shell (Dark)</strong> · Top icon navigation with night-friendly palette</sub>
    </td>
  </tr>
</table>

### 2. Security Center (6-Card Bento Hub) & Transparent Cleanup

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/security-hub.png" alt="Security Center Bento Hub" width="100%" /><br />
      <sub><strong>Security Center</strong> · Status banner + 6 drill-down cards (Scan, Protection, Baseline, Hardening, ASR, Audit)</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/cleanup-explain.png" alt="Transparent Cleanup Explanations" width="100%" /><br />
      <sub><strong>Transparent Cleanup</strong> · Shows why items are cleanable, recovery method, untouched data &amp; <code>pcctl</code> command</sub>
    </td>
  </tr>
</table>

### 3. Read-Only Space Treemap & Boot Time Trend

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/space-treemap.png" alt="Space Analysis Treemap" width="100%" /><br />
      <sub><strong>Space Treemap</strong> · Skips reparse points &amp; cloud placeholders, deduplicates hard links</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/boot-trend.png" alt="Boot Time Trend" width="100%" /><br />
      <sub><strong>Boot Time Trend</strong> · Separates telemetry sources with non-elevated System/Winlogon fallback</sub>
    </td>
  </tr>
</table>

### 4. Diagnostic Wizard · 7-Tab Toolbox · Unified Recovery Center

<table>
  <tr>
    <td width="33%" align="center">
      <img src="docs/screenshots/diagnostics-wizard.png" alt="Diagnostic Wizard" width="100%" /><br />
      <sub><strong>Diagnostic Wizard</strong><br />7 scenarios + sanitized HTML / MD / JSON export</sub>
    </td>
    <td width="33%" align="center">
      <img src="docs/screenshots/toolbox-hub.png" alt="Diagnostics & Repair Toolbox" width="100%" /><br />
      <sub><strong>7-Tab Toolbox</strong><br />PE deps, file locks, PATH, Hosts, hash verifier</sub>
    </td>
    <td width="33%" align="center">
      <img src="docs/screenshots/recovery-center.png" alt="Unified Recovery Center" width="100%" /><br />
      <sub><strong>Recovery Center</strong><br />Centralized quarantine, backups &amp; operation logs</sub>
    </td>
  </tr>
</table>

### 5. 9 Built-In Theme Styles & External Theme Packs

<p align="center">
  <img src="docs/screenshots/themes-showcase.png" alt="Theme Styles Showcase" width="100%" /><br />
  <sub>Includes <strong>Sky Blue</strong>, <strong>Clay House</strong>, <strong>Plain Colour</strong>, <strong>Ink Wash</strong>, <strong>Pixel Days</strong>, <strong>Neon Night</strong>, <strong>Aurora Glass</strong>, <strong>Botanical</strong>, and <strong>Riso Poster</strong>, plus safe external theme packs (<a href="docs/theming-guide.md">docs/theming-guide.md</a>)</sub>
</p>

### 6. Tray Quick Flyout & 56px 4-Mode Floating Orb

<p align="center">
  <img src="docs/screenshots/desktop-widgets.png" alt="Tray Flyout & Floating Orb" width="100%" /><br />
  <sub>Corner tray flyout (3×2 quick actions, live meters, last boot duration) and opt-in 56px circular floating orb (Memory, Network, Game, Overview — scroll wheel to cycle)</sub>
</p>

---

## 🧩 Feature Overview

| Module | Capabilities | Privileges & Recoverability |
| --- | --- | --- |
| **Security Center** | Threat scan, real-time protection & firewall, VBS/HVCI/BitLocker/LSA baseline, 6-item home hardening checklist, Defender advanced policy (ASR / CFA / exclusion audit), 30-day events & persistence audit, optional disabled-by-default multi-engine read-only scan | Read-only without elevation; machine changes via installed Helper with backup & rollback |
| **Cleanup & Tidy** | **102 curated rules** (built-in + ECDSA P-256 signed rule packs), plain-language explanations & exclusions, system cache estimate, empty folders & broken shortcuts | Scan → plan → one-time approval → handle verification; 30-day quarantine / Recycle Bin |
| **Space Analysis** | Read-only Treemap, extension breakdown, large files, 3-stage duplicate finder (`XxHash3` + `SHA-256`), perceptual similar images, **disk space change tracking** (30 snapshots / 5 MB), **app storage footprint** | Strictly read-only scans; deletions move to Recycle Bin and keep ≥1 copy per duplicate group |
| **Apps & Runtimes** | Installed apps (real icons + list export), WinGet updates (ignore version & running-app warnings), official Microsoft Runtimes (never downloads loose DLLs), zombie uninstallers & leftover diff | Uninstall always stays unelevated; WinGet requires confirmation with zero silent EULA flags |
| **Toolbox (7 Tabs)** | DLL/PE dependency & signature inspector, whitelisted Windows repair box, file-lock finder (Restart Manager), read-only `.reg` preview, streaming hash verifier & BYOK DPAPI reputation lookup, async PATH cleaner (diff preview + 50-backup rotation), structured Hosts editor | Ambiguous entries (denied / network / unmounted / unexpanded) are preserved by default |
| **Network** | Default-offline adapter / proxy / Hosts / connection readout; on-demand layered probe, Wi-Fi / traceroute diagnostics, firewall rule audit; reversible DNS flush & proxy toggle | 5-field external conflict detection before restoring proxy settings |
| **Hardware & Power** | Driverless CPU / RAM / motherboard / GPU / battery health & trends; installed edition reads S.M.A.R.T. / NVMe health logs via Helper on demand | Zero kernel drivers; sanitized report export |
| **More Utilities** | Unified Recovery Center, leftover manager, user-mode popup guard (observe-first), 5-category Explorer context-menu manager (`LegacyDisable`), third-party services manager (disable-only, core OS locked), 7-scenario diagnostic wizard, developer environment center (10 toolchains / WSL / Docker / 11 build caches) | Least privilege & backup-first across every action |
| **Boost & Startup** | Graceful background app & port closing; user/machine startup management; **boot time history trend** | All startup toggles are reversible |

---

## 📦 Download & Editions

Install from the **[Microsoft Store](https://apps.microsoft.com/detail/9N115CJ0V05T)**, or download from **[GitHub Releases (v0.6.0)](https://github.com/web-casa/openPCManager/releases/tag/v0.6.0)**. Requires **Windows 10 2004 (19041) / Windows 11 or later**.

| Edition | File / Channel | `OpenPCManager.Helper.exe` | Best For |
| --- | --- | :---: | --- |
| **Installer (recommended)** | `*-win-x64-setup.exe` (`57.0 MB`)<br>`*-win-arm64-setup.exe` (`51.5 MB`) | ✅ Included (isolated on-demand elevation) | Reversible machine-scope startup, context menu, PATH/Hosts & Defender settings |
| **Portable** | `*-win-x64-portable.zip` (`77.9 MB`)<br>`*-win-arm64-portable.zip` (`73.0 MB`) | ❌ Excluded (user-mode only) | Zero-install use; machine settings remain read-only |
| **Framework-Dependent (`-fd`)** | `*-fd-setup.exe` (`13.8 MB`) / `*-fd-portable.zip` (`16.1 MB`) | Matches edition | Systems that already have `.NET 11 Desktop Runtime` installed |
| **Microsoft Store (MSIX)** | `53660AlanM.openpcmanager` (Store ID [`9N115CJ0V05T`](https://apps.microsoft.com/detail/9N115CJ0V05T)) | ❌ Excluded (Store compliant) | Microsoft-signed with automatic Store updates ([packaging/msix/README.md](packaging/msix/README.md)) |
| **WinGet Manifest** | `WebCasa.openPCManager` ([packaging/winget/](packaging/winget/)) | Same as Installer | Updated with official `v0.6.0` installer SHA256 hashes |

### Verify Download Integrity (PowerShell)

> Direct-download builds are currently unsigned, so Windows SmartScreen may show an unknown publisher prompt. Verify every file against `SHA256SUMS.txt` from the official GitHub Release:

```powershell
Get-FileHash .\openPCManager-0.6.0-win-x64-setup.exe -Algorithm SHA256
```

---

## 💻 Read-Only `pcctl` CLI & Local MCP Server

`pcctl.exe` outputs sanitized JSON (masking usernames and full paths by default) for read-only inspection and proposals — it can **never** approve, mutate settings, or delete files:

```powershell
pcctl scan
pcctl clean inspect --scan-id <id> --candidate-id <id>
pcctl plan --scan-id <id> --free-gb 20
pcctl health
pcctl network
pcctl hardware
pcctl audit
```

### Local Read-Only MCP (`stdio`, 16 Tools)

See [docs/mcp.md](docs/mcp.md) and [docs/schema/pcctl.schema.json](docs/schema/pcctl.schema.json):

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

Tools: `get_system_health`, `list_clean_rules`, `list_recent_scans`, `run_clean_scan`, `inspect_clean_candidate`, `propose_clean_plan`, `list_startup_items`, `list_installed_apps`, `get_network_status`, `get_hardware_health`, `get_defender_exclusions`, `get_firewall_summary`, `get_defender_events`, `get_persistence_audit`, `get_power_diagnostics`, `get_system_audit`.

---

## 🏗️ Architecture & Safety Model

```text
openPCManager/
├── src/OpenPCManager.App       # WPF UI (Classic & Simple shells, 9 themes, tray flyout, 56px orb, 4-lang .resx)
├── src/OpenPCManager.Core      # Pure domain logic (rules, ApprovalGate, plans, snapshots, backup models)
├── src/OpenPCManager.Windows   # Windows API integrations (scanner, Defender/WMI, network, hardware, Restart Manager)
├── src/OpenPCManager.Helper    # Isolated elevated helper (installed edition only; pinned Program Files + named pipe)
├── src/OpenPCManager.Cli       # Read-only pcctl CLI & stdio MCP server (16 read-only tools)
├── tests/OpenPCManager.Tests   # 1,186 automated unit & regression tests
├── website/ & website-fluent/  # Bilingual openpcmanager.com static site & assets
└── packaging/                  # Microsoft Store MSIX template & WinGet 1.9.0 manifests
```

### Unified Safe Operation Pipeline

```text
Read current state → Build plan → Show diff & impact → One-time explicit approval (ApprovalGate)
   → Re-verify file handle / live value → Backup & read-back verify → Execute → Log to Recovery Center
```

---

## 🔧 Build, Test & Package

### Prerequisites

- Windows 10 2004 (19041) or later (`x64` / `ARM64`)
- [.NET SDK 11.0.101](global.json)
- Optional: [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`ISCC.exe`) and Windows SDK (`makeappx.exe`)
- Optional: Node.js 24 (static website build verification)

```powershell
# Clone with rule-parser submodule
git clone --recurse-submodules https://github.com/web-casa/openPCManager.git
# Or initialize afterwards:
git submodule update --init

# Restore, zero-warning Release build & full test suite
dotnet restore OpenPCManager.slnx
dotnet build OpenPCManager.slnx -c Release --no-restore /warnaserror
dotnet test OpenPCManager.slnx -c Release --no-build

# Run desktop app
dotnet run --project src/OpenPCManager.App

# Build full 8-package release matrix + SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -Command "& { .\tools\publish.ps1 -Rid @('win-x64','win-arm64') -AppVersion 0.6.0 -IncludeInstallerStage -IncludeFrameworkDependent -PackageRelease }"

# Stage & bundle dual-arch Microsoft Store MSIX (zero Helper)
powershell -ExecutionPolicy Bypass -File tools/package-msix.ps1 -AppVersion 0.6.0

# Run UI automation smoke test against temporary fixtures
powershell -ExecutionPolicy Bypass -File tools/ui-smoke.ps1 -Exe artifacts/win-x64/openPCManager.exe
```

<details>
<summary><strong>Development & Screenshot CLI Flags (disabled in installed and Store editions)</strong></summary>

- `--shell Simple|Classic`: Select the Simple or Classic shell
- `--theme System|Light|Dark`: Override Light / Dark theme mode
- `--style sky-blue|clay|flat|ink|pixel|neon|aurora|botanical|riso`: Select a built-in theme style
- `--lang en|zh-Hans|zh-Hant|de|pseudo`: Override the UI language
- `--page <name>`: Navigate directly to a page on launch (e.g. `Home`, `Security`, `Cleanup`, `Space`, `Startup`, `Diagnostics`, `Toolbox`, `History`)
- `--open palette|confirm|result|scan|preview|spacescan|largescan|dupscan|netprobe|netconn|hwstorage|hwbattery|boot|appstorage|tray|monitor`: Open a specific dialog or panel
- `--mode Memory|Network|Game|Overview`: Select the floating orb mode when used with `--open monitor`
- `--size 1280x800`: Set the window size
- `--scan-root <dir>`: Restrict scans to an isolated directory under `%LocalAppData%\Temp` containing a `.openpcmanager-test-root` marker file
- `--settings <file>`: Use a temporary settings file
- `--screenshot <png>`: Render off-screen to a PNG file and exit

</details>

---

## 📚 Documentation & Links

- [Changelog (CHANGELOG.md)](CHANGELOG.md)
- [Privacy Policy (PRIVACY.md)](PRIVACY.md)
- [Security Policy (SECURITY.md)](SECURITY.md)
- [Third-Party Notices & Credits (THIRD-PARTY-NOTICES.md)](THIRD-PARTY-NOTICES.md)
- [MCP Guide (docs/mcp.md)](docs/mcp.md) · [Cleanup Rules (docs/rules.md)](docs/rules.md) · [Theme Pack Guide (docs/theming-guide.md)](docs/theming-guide.md)
- [Production Rule-Pack Keys (docs/rulepack-production-keys.md)](docs/rulepack-production-keys.md) · [Roadmap (docs/roadmap.md)](docs/roadmap.md)

---

## 📄 License & Attribution

- Built and maintained by **[WebCasa (web.casa)](https://web.casa)** · Official website: **[openpcmanager.com](https://openpcmanager.com/en/)**.
- Licensed under **[GPL-3.0-or-later](LICENSE)**; adapted Winapp2 rule data is licensed under CC-BY-SA-4.0 (see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)).
- OpenPCManager is an independent open-source project and is not affiliated with Microsoft or Microsoft PC Manager. Windows is a trademark of Microsoft.
