// Generates /llms.txt and /llms-full.txt for AI assistants and retrieval agents.
import { REPO, STORE, VERSION, TESTS } from './layout.mjs';
import { FEATURES } from './features/index.mjs';
import { DOC_SLUGS, DOCS } from './docs.mjs';

const clean = (s) => String(s).replace(/`([^`]+)`/g, '$1').replace(/\s+/g, ' ').trim();

export function buildLlmsTxt(siteUrl) {
  const base = siteUrl || 'https://openpcmanager.com';
  const enFeatures = FEATURES.map((f) => `- [${f.en.name}](${base}/en/features/${f.slug}/): ${clean(f.en.shortDesc)}`).join('\n');
  const zhFeatures = FEATURES.map((f) => `- [${f.zh.name}](${base}/features/${f.slug}/): ${clean(f.zh.shortDesc)}`).join('\n');
  const docLines = DOC_SLUGS.flatMap((slug) => [
    `- [${DOCS.en[slug].title} (EN)](${base}/en/${slug}/) / [${DOCS.zh[slug].title} (中文)](${base}/${slug}/): ${clean(DOCS.en[slug].description)}`,
  ]).join('\n');

  return `# OpenPCManager（开放电脑管家）

> OpenPCManager (开放电脑管家) is a free, open-source, offline-first Windows 10 (2004+) and Windows 11 PC manager built by WebCasa (web.casa) under GPL-3.0-or-later. It provides 102 public cleanup rules with explicit one-time approval, a 6-card Microsoft Defender Security Center, read-only Treemap space analysis, a Unified Recovery Center, driverless hardware health monitoring, and a read-only pcctl CLI with 16 local stdio MCP tools. It is an independent project not affiliated with Microsoft or Microsoft PC Manager.

## Official Links
- Website (中文): ${base}/
- Website (English): ${base}/en/
- Feature Directory: ${base}/features/ | ${base}/en/features/
- Source Code (GitHub): ${REPO}
- Latest Release (v${VERSION}): ${REPO}/releases/tag/v${VERSION}
- Microsoft Store: ${STORE}
- Publisher: https://web.casa
- Full AI Knowledge Dossier: ${base}/llms-full.txt

## Key Facts (v${VERSION}, updated 2026-12-29)
- License: GPL-3.0-or-later (adapted Winapp2 rule data under CC-BY-SA-4.0)
- Supported OS: Windows 10 2004 (19041) and Windows 11, native x64 and ARM64
- Editions: Installer (with isolated elevated Helper), Portable (user-mode only, zero Helper), Framework-dependent (-fd, ~13.8 MB), Microsoft Store MSIX (53660AlanM.openpcmanager / Store ID 9N115CJ0V05T, user-mode only)
- Measured idle memory (WorkingSetPrivate): Win10 2004 x64 = 76.7 MB Classic Home / 21.1 MB Tray + 56px Orb; Win11 ARM64 = 96.7 MB / 19.2 MB
- Self-contained installer size: 57.0 MB (x64) / 51.5 MB (ARM64)
- Automated verification: ${TESTS} / ${TESTS} unit tests passing; real-machine x64 acceptance on Win11 26100 & Win10 Pro 2004 (19041.264)
- Safety & privacy: Zero telemetry, zero ads, no accounts, zero background outbound requests, zero third-party kernel drivers (no WinRing0), no generic registry cleaners
- AI / automation: pcctl CLI and pcctl mcp (16 read-only, redacted tools over local stdio; zero listening ports; cannot approve or delete)

## Features (English)
${enFeatures}

## 功能页面（简体中文）
${zhFeatures}

## Documentation, Policies & Releases
${docLines}
`;
}

export function buildLlmsFullTxt(siteUrl) {
  const base = siteUrl || 'https://openpcmanager.com';
  const featureBlocks = FEATURES.map((f) => {
    const c = f.en;
    const z = f.zh;
    const does = c.does.map((x) => `  - ${clean(x)}`).join('\n');
    const never = c.never.map((x) => `  - ${clean(x)}`).join('\n');
    return `### ${c.name} (${z.name})
- URLs: ${base}/en/features/${f.slug}/ | ${base}/features/${f.slug}/
- Summary: ${clean(c.lead)}
- Badges: ${c.badges.join(' | ')}
- What it does:
${does}
- What it never does:
${never}`;
  }).join('\n\n');

  const mcpTools = FEATURES.find((f) => f.slug === 'cli-mcp').en.detail.rows
    .map(([name, desc]) => `- \`${clean(name)}\`: ${clean(desc)}`)
    .join('\n');

  return `# OpenPCManager（开放电脑管家） — Complete Factual Reference

> OpenPCManager is a free, open-source, offline-first Windows 10 (2004+) / Windows 11 PC manager published by WebCasa (https://web.casa) at ${base}. Licensed under GPL-3.0-or-later. Independent open-source project, NOT affiliated with Microsoft or Microsoft PC Manager.

## Quick Identity
- Product Name: OpenPCManager (English) / 开放电脑管家 (Simplified Chinese)
- Current Version: v${VERSION} (2026-12-29)
- Publisher: WebCasa (https://web.casa)
- Official Website: ${base}/ (zh-CN) and ${base}/en/ (en)
- Repository: ${REPO}
- Releases & Checksums: ${REPO}/releases/tag/v${VERSION} (includes SHA256SUMS.txt)
- Microsoft Store: ${STORE}
- Tech Stack: C# / .NET 11 / WPF / WPF-UI (x64 & ARM64 native)
- Supported Languages: Simplified Chinese (zh-Hans), Traditional Chinese (zh-Hant), English (en), German (de)

## Measured Benchmarks & Footprint (v${VERSION})
- Windows 10 2004 x64 idle RAM (Classic Home, WorkingSetPrivate): 76.7 MB
- Windows 10 2004 x64 Tray + 56px Orb RAM (WorkingSetPrivate): 21.1 MB
- Windows 11 ARM64 idle RAM (Classic Home, WorkingSetPrivate): 96.7 MB
- Windows 11 ARM64 Tray + 56px Orb RAM (WorkingSetPrivate): 19.2 MB
- Self-contained installer size: x64 57.0 MB / ARM64 51.5 MB
- Framework-dependent (-fd) installer size: ~13.8 MB (requires .NET 11 Desktop Runtime)
- Unit tests: ${TESTS} / ${TESTS} passing
- Public cleanup rules: 102 (plus offline ECDSA P-256 signed rule packs)

## Edition Comparison
- Installer (recommended): Includes isolated OpenPCManager.Helper.exe (launched only from Program Files\\openPCManager over authenticated named pipe) for reversible machine-level edits (startup, services, context menu, PATH/Hosts, hardening, Defender ASR/CFA).
- Portable: User-mode only, zero Helper executable. System-level settings stay read-only.
- Framework-dependent (-fd): Same privileges as Installer or Portable, smaller download requiring .NET 11 Desktop Runtime.
- Microsoft Store MSIX (53660AlanM.openpcmanager / Store ID 9N115CJ0V05T): User-mode only, zero Helper, Microsoft-signed, Store-managed updates (hides GitHub update checker).

## Core Safety Principles
- Offline by default: zero background outbound requests, zero telemetry, zero ads, no accounts.
- Optional opt-in network features only: manual update check (api.github.com, hidden in MSIX), signed rule-pack check (raw.githubusercontent.com, off by default), manual network probes, BYOK SHA-256 hash lookup (DPAPI-protected API key, off by default), confirmed WinGet operations.
- Scan -> Plan -> Explain -> One-time Approval (ApprovalGate) -> Same-handle re-verification -> Backup & read-back verify -> Execute -> Record.
- No third-party kernel drivers (never bundles WinRing0).
- No generic registry cleaners, no forced RAM-killer buttons, no auto-disable Windows Update, no loose DLL downloads.

## All 16 Features
${featureBlocks}

## Read-Only MCP Tools (pcctl mcp over local stdio)
Zero listening ports, username and path redaction enabled by default, zero write/approve/delete permissions:
${mcpTools}

\`\`\`json
{
  "mcpServers": {
    "openpcmanager": {
      "command": "C:\\\\Program Files\\\\openPCManager\\\\pcctl.exe",
      "args": ["mcp"]
    }
  }
}
\`\`\`

## Key Policy & Release Pages
- Changelog: ${base}/en/changelog/ | ${base}/changelog/
- Privacy Policy: ${base}/en/privacy/ | ${base}/privacy/
- Security Policy: ${base}/en/security/ | ${base}/security/
- Third-Party Notices & Credits: ${base}/en/notices/ | ${base}/notices/
`;
}
