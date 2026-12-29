# Changelog

All notable changes to **OpenPCManager（开放电脑管家）** are documented in this file.

## [0.6.0] - 2026-12-29

### Highlights

- **Security Center Redesign (6-Card Bento Hub)**: Replaced the legacy security layout with a unified status banner and 6 symmetrical drill-down cards (Virus & Threat Scan, Real-Time Protection & Firewall, System & Hardware Baseline, Home PC Hardening, Defender Advanced Policy, and Security Audit & Popup Guard). Added ASR rules, Controlled Folder Access (CFA), exclusion risk audit, 30-day Defender events, IFEO/Root CA/browser extension persistence audit, and optional disabled-by-default multi-engine read-only scanning.
- **Unified Recovery Center**: Consolidated quarantine items, user/machine PATH backups, Hosts backups, proxy backups, leftover/context-menu backups, and operation logs into a single recoverable dashboard with KPI summaries and category filters.
- **Disk Space Change Tracking & Transparent Cleanup Rules**: Added baseline-selectable disk snapshot diffs (capped at 30 snapshots / 5 MB) to pinpoint which folders grew or shrank, plus plain-language cleanup explanations (what will be removed, recovery path, what is never touched) and one-click rule exclusions.
- **Diagnostic Wizard & Developer Environment Center**: Added a 7-scenario PC problem diagnostic wizard (with sanitized HTML/Markdown/JSON report export) and a read-only developer center inspecting 10 toolchains, WSL/Docker `.vhdx` disks, and 11 build-cache categories.
- **Boot Time Trend & App Storage Footprint**: Added boot duration history under Startup (Event 100/101 with non-elevated System/Winlogon fallback, keeping metric/kind separated and never persisting slow-app names) and read-only App Storage association under Space Analysis (app install / pure cache / user data with global hard-link deduplication).
- **WinGet, Runtimes & Global Task Center**: Expanded software management into 3 tabs (Installed Apps, WinGet Updates with ignore-version/running-app warnings & list export, and official Microsoft Runtimes), plus a lightweight bottom global task status pill in both shells.
- **9 Built-in Theme Styles & External Theme Pack Framework**: Added Sky Blue, Clay Cottage, Flat Minimal, Ink Wash, Pixel Retro, Neon Night, Aurora Glass, Botanical Sketch, and Risograph Poster themes with full artwork and safe external theme-pack loading.
- **Desktop Tray Flyout & 56px Multi-Mode Floating Orb**: Completed the concept #9 corner flyout panel (3×2 quick actions, live meters, check button) and a crisp 56px circular desktop orb supporting Memory, Network, Game, and Overview modes with mouse-wheel mode switching.
- **Memory Optimization**: Implemented lazy page visual-tree hosting, bitmap decode resizing with cache cap, real `MainWindow` teardown on minimize-to-tray (`MemoryTrimmer`), 16 lazy secondary ViewModels, and GC conservation tuning (`ConserveMemory=7`, `RetainVM=false`). Measured on Windows 10 2004 x64: Classic Home idle `76.7 MB` `WorkingSetPrivate`; Tray + Floating Orb `21.1 MB` `WorkingSetPrivate`.
- **Windows 10 2004 Baseline & Microsoft Store MSIX Channel**: Lowered minimum supported OS to **Windows 10 2004 (`10.0.19041.0`)**, added user-mode-only MSIX packaging (`53660AlanM.openpcmanager` / Store ID `9N115CJ0V05T`, hiding external update checks inside Store builds), updated branding to **OpenPCManager（开放电脑管家）** with product icon #03, and added open-source credits with `web.casa` / `openpcmanager.com` attribution.
- **Static Official Website & Release Automation**: Added the `openpcmanager.com` bilingual static website (`website/`) and design concepts (`design/website/`), upgraded GitHub Actions workflows to native Node 24 actions, added automated MSIX bundle & GitHub Release publishing, and serialized `rulepack-sign` test runs to eliminate CI flakiness.

### Reliability, Security & Localization Fixes

- Hardened PATH cleanup & backups (distinguishing inaccessible, network, unmounted, and unexpanded entries; 50-backup rotation with post-write read-back verification) and added 5-field conflict detection to proxy restore.
- Split oversized `ListPages` and `OverlayViewModel` files for maintainability and resolved all Codex / Pi DeepSeek / Pi Kimi pre-release cross-review findings.
- Localized remaining hardcoded strings across `en`, `zh-Hans`, `zh-Hant`, and `de` (100% `.resx` key parity) and fixed singular/plural grammar in Home and Boot Trend views.
- Verified with `1,186 / 1,186` unit tests and real-machine x64 acceptance testing on both **Windows 11 LTSC 2024 (`26100`)** and **Windows 10 Pro `2004` (`19041.264`)** (silent install/uninstall, `--scan-root` release gate, 5 `pcctl` CLI commands, 16 read-only MCP tools, 9/9 elevated `qa-probe` checks, portable zero-Helper check, GUI screenshots, and zero-residue uninstall).

## [0.5.0] - 2026-12-28

- Completed multi-wave Wave 1–3 development including extended diagnostic toolbox, PE dependency & signature inspector, restart-manager file-lock finder, streaming hash verifier, BYOK DPAPI reputation lookup, third-party services management, Wi-Fi/traceroute diagnostics, firewall auditing, similar-image deduplication, and expanded WinGet/Defender integration.

## [0.4.0] - 2026-12-28

- Added default-offline network diagnostics, driverless hardware health monitoring (`Hardware.Info` + native battery/storage APIs), offline ECDSA P-256 signed rule packs (`tools/rulepack-sign.ps1`), read-only `pcctl mcp` server, and cross-review regression hardening.

## [0.3.0] - 2026-12-28

- Added Treemap space analysis, large-file cleanup, 3-stage duplicate file finder (`XxHash3` + `SHA-256`, recycle-bin only with guaranteed kept copy), dual-arch CI `ui-smoke` verification, and release checklist.

## [0.2.0] - 2026-12-27

- Added isolated elevated Helper (`OpenPCManager.Helper.exe`) for machine-level actions, popup guard, context-menu manager, home PC hardening checklist, uninstall leftover diff, and real application icon extraction.
