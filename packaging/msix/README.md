# Microsoft Store MSIX 打包说明（OpenPCManager / 开放电脑管家）

官网：[openpcmanager.com](https://openpcmanager.com) · 出品：[WebCasa（web.casa）](https://web.casa)

**已上架**（2026-12-31 确认）：<https://apps.microsoft.com/detail/9N115CJ0V05T>。以后发新版是在 Partner Center 给现有应用提交更新。

## Partner Center 身份信息

| 字段 | 值 |
| --- | --- |
| `Package/Identity/Name` | `53660AlanM.openpcmanager` |
| `Package/Identity/Publisher` | `CN=84AC3716-04E0-4D67-8951-0D3E51674CA0` |
| `Package/Properties/PublisherDisplayName` | `AlanM.` |
| Package Family Name (PFN) | `53660AlanM.openpcmanager_909n0052ampem` |
| Package SID | `S-1-15-2-1161055682-3989084305-3974838867-2634172036-3645371298-1723208564-450881906` |
| Store ID | `9N115CJ0V05T` |

## 打包步骤

需要已安装 Windows 10/11 SDK（含 `makeappx.exe`）用于最终 `.msix` / `.msixbundle` 封包；如未安装 SDK，脚本仍会生成已校验的 staging 目录与展开后的 `AppxManifest.xml`：

```powershell
powershell -ExecutionPolicy Bypass -File tools/package-msix.ps1 -AppVersion 0.6.0
```

产出目录：`artifacts/msix/`

- `stage-x64/`、`stage-arm64/`：已校验无 `OpenPCManager.Helper*` 泄漏、含 `zh-Hans`/`zh-Hant`/`de` 卫星资源 DLL 与 6 张视觉资源 PNG。
- `OpenPCManager-0.6.0-x64.msix` / `OpenPCManager-0.6.0-arm64.msix`（检测到 `makeappx.exe` 时自动生成）。
- `OpenPCManager-0.6.0.msixbundle`（双架构合并包，直接上传至 Partner Center，**由 Microsoft Store 自动签名，无需自购代码签名证书**）。

## 自动化发布与上架素材

- **GitHub Release 自动附带**：[.github/workflows/release.yml](../../.github/workflows/release.yml) 每次打 `v*` 标签发版时，都会自动在 GitHub Release 资产与 `SHA256SUMS.txt` 中附带 `OpenPCManager-<ver>.msixbundle` 与 `MSIX-SHA256SUMS.txt`，同时保留 `openPCManager-v<ver>-msix-store` 工作流产物（含独立 `x64`/`arm64` `.msix`）。
- **商店上架文案与过审说明**：[store-listing.md](store-listing.md)（简体中文 + English 逐字段复制稿，含 `runFullTrust` 审核员说明）。
- **商店精准尺寸图片**：[store-assets/](store-assets/)（`300×300` 图标、`720×1080` 海报、`1080×1080` 封面、`1920×1080` 顶部横幅，以及中英文各 6 张 `1920×1080` 桌面端展示截图）。

## 微软商店合规清单

1. **绝不包含提权 Helper**：`tools/package-msix.ps1` 强制校验 0 个 `OpenPCManager.Helper*` 文件；运行时 `RuntimeEnvironmentDetector.IsPackagedMsix()` 也会强制关闭 Helper 通道。
2. **隐藏外部更新器（Policy 10.2.3）**：`IsPackagedMsix == true` 时自动隐藏「设置」里的 GitHub Release 检查更新入口，商店版本由 Microsoft Store 统一更新。
3. **禁用开发开关**：`--scan-root` / `--screenshot` / `--style` 等参数在商店包内自动忽略/禁用。
4. **隐私与官网链接**：在 Partner Center 填入隐私政策页面、支持网址 `https://openpcmanager.com` 与发布者网站 `https://web.casa`。
5. **受限能力说明**：仅声明 `runFullTrust`（桌面桥 WPF 标准能力），提交认证时简述用于本地只读系统体检、用户目录安全清理与硬件状态读取。

## 本地侧载测试（自签测试证书）

```powershell
Add-AppxPackage .\artifacts\msix\OpenPCManager-0.6.0-x64.msix
Get-AppxPackage 53660AlanM.openpcmanager
```
