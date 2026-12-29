# Privacy Policy / 隐私政策

Last updated: 2026-12-29

**OpenPCManager（开放电脑管家）** is an open-source Windows utility published by [WebCasa](https://web.casa) ([openpcmanager.com](https://openpcmanager.com)). It is designed to be **offline-first, transparent, and ad-free**.

## 1. Data Collection

- **Zero telemetry**: OpenPCManager does not collect analytics, usage statistics, crash telemetry, advertising identifiers, or personal profiles.
- **No accounts or logins**: No account registration is required.
- **No automatic file uploads**: Files scanned during cleanup, duplicate detection, space analysis, PE inspection, or Defender scans are processed locally on your device and are never uploaded automatically.

## 2. Optional Network Features (Explicit Opt-In)

OpenPCManager makes **no background outbound requests** by default. Network access happens only when you explicitly enable or trigger a feature:

| Feature | Destination | Data Sent |
| --- | --- | --- |
| Manual update check *(hidden in Microsoft Store MSIX builds)* | `api.github.com` | Standard HTTPS request to check the latest release version |
| Signed rule-pack check *(off by default)* | `raw.githubusercontent.com` | Standard HTTPS request to fetch signed rule-pack metadata |
| Network connectivity probe *(manual click)* | User-configured probe targets / DNS | Standard DNS/TCP/ICMP diagnostic checks initiated by you |
| File hash reputation lookup *(off by default, BYOK)* | User-configured provider API | Only the SHA-256 hash you choose to query, using your own DPAPI-protected API key |
| WinGet package install / update *(manual approval)* | Configured WinGet / Microsoft sources | Standard `winget` CLI requests after your explicit confirmation |

## 3. Local Data Stored on Your PC

All runtime data stays on your device:

- Settings, scan snapshots, disk-space history, boot-duration history (without storing slow-app names on disk), and operation journals under `%LocalAppData%\openPCManager` (or your chosen portable settings path).
- Quarantined files and user-scope backups under `%LocalAppData%\openPCManager`.
- Machine-scope backups (installed edition only) under `%ProgramData%\openPCManager`, writable only by Administrators / `SYSTEM`.
- `pcctl` CLI and read-only MCP server mask usernames and full user paths by default and run strictly over local stdio.

You can restore backups, clear history, or delete quarantine items directly from the app's **Recovery Center / Operation History**, or remove the folders above when uninstalling.

## 4. Microsoft Store (MSIX) Edition

The Microsoft Store edition (`53660AlanM.openpcmanager`) runs strictly in user mode without `OpenPCManager.Helper.exe` and disables the built-in GitHub Release update checker; updates are managed by the Microsoft Store.

## 5. Contact

For privacy questions or issues, please open an issue at <https://github.com/web-casa/openPCManager/issues> or visit <https://openpcmanager.com>.

---

# 隐私政策摘要（中文）

**开放电脑管家（OpenPCManager）** 由 [WebCasa](https://web.casa)（[openpcmanager.com](https://openpcmanager.com)）出品，坚持**默认离线、零遥测、无广告、无账号登录**。

- **零数据收集**：不采集使用统计、行为遥测、崩溃上报或任何广告标识符，也不自动上传本机文件。
- **联网功能默认关闭 / 按需触发**：仅在你主动开启或点击时访问外部地址（GitHub Release 更新检查、签名规则包检查、手动网络探测、自备 API Key 的 SHA-256 信誉查询、经确认的 WinGet 操作）。微软商店 MSIX 版会隐藏外部更新检查，统一由商店更新。
- **全部数据仅存本机**：设置、扫描快照、磁盘变化与开机耗时历史、隔离区与操作日志均仅保存在本机用户目录；安装版系统级备份保存在仅管理员 / `SYSTEM` 可写的 `%ProgramData%\openPCManager`。
- **联系与反馈**：<https://github.com/web-casa/openPCManager/issues> 或 <https://openpcmanager.com>。
