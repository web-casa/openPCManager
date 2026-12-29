# Security Policy / 安全策略

## Supported Versions

| Version | Supported |
| --- | --- |
| `0.6.x` | Yes |
| `< 0.6.0` | No (please upgrade to the latest release) |

## Reporting a Vulnerability

If you discover a security vulnerability in OpenPCManager (including privilege-escalation risks in `OpenPCManager.Helper.exe`, cleanup safety bypasses, rule-pack verification flaws, or IPC issues), please **do not** disclose it in a public issue before a fix is available.

Please report it privately via **GitHub Security Advisories**:

- <https://github.com/web-casa/openPCManager/security/advisories/new>

Include, when possible:

1. Affected version, edition (Installer / Portable / Microsoft Store MSIX), architecture (`x64` / `ARM64`), and Windows build.
2. Clear reproduction steps or a minimal proof of concept.
3. Expected vs. actual behavior and impact assessment.

## Security Design Guarantees

- **No third-party kernel drivers**: Hardware health monitoring relies strictly on native Windows APIs and user-mode libraries (`Hardware.Info`).
- **Isolated elevation**: Portable and MSIX editions never ship `OpenPCManager.Helper.exe`. The installed edition launches the Helper strictly from `Program Files\openPCManager` over an authenticated named pipe with fail-closed argument and caller checks.
- **Fail-closed cleanup safety**: Scan, plan, one-time approval (`ApprovalGate`), and execution are separated, with file-handle identity verification, reparse-point / cloud-placeholder rejection, and mandatory keep-one-copy guards for duplicates.
- **Signed rule packs**: External rule packs are verified offline using ECDSA P-256 (`SHA-256`) public keys pinned in `RulePackPolicy`. Signing private keys are never stored in this repository or CI.
- **Read-only CLI / MCP**: `pcctl` and `pcctl mcp` are strictly read-only and cannot approve, modify settings, or delete files.
- **Release integrity**: Every GitHub Release includes `SHA256SUMS.txt`. Unsigned direct-download builds should be verified against `SHA256SUMS.txt` before execution; Microsoft Store MSIX packages are signed by Microsoft.
