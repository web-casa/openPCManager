# openPCManager v0.2.0 发布核查清单

最后更新：2026-12-27。

## 技术与自动化门禁

- [x] **版本号与元数据**：`Directory.Build.props` 与 `tools/installer.iss` 统一升级至 `0.2.0`。
- [x] **四语言卫星资源**：`OpenPCManager.App.csproj` 开启 `en;zh-Hans;zh-Hant;de`，发布脚本校验 `zh-Hans` / `zh-Hant` / `de` 资源 DLL 齐全。
- [x] **独立代码交叉审查**：对 `1236bc4..3f3bf43` 完成 Pass A（三路 `Codex + DeepSeek + Kimi`）与 Pass B（双路 `Codex + DeepSeek`），无截断、无 P0；核实问题已于 `9b90a88` 修复并补齐回归测试。
- [x] **编译与测试**：`Release` 构建 0 警告、0 错误；单元测试 **430 / 430** 通过（含真实图标提取/安全拒载与切壳 STA GC 回归测试）。
- [x] **卸载页真实软件图标**：桌面软件按 `DisplayIcon`（含自动更新旧版本目录回退）→ MSI `ProductIcon`（支持无扩展名 `ARPIcon`）→ `InstallLocation` 主程序 `.exe` → 非 MSI 卸载 `.exe` 顺序安全提取；商店应用解析 `AppxManifest.xml` 并按非高对比度/无底衬优先选取本地 PNG（严格校验规范路径在 `WindowsApps` 包内且非重解析点/云占位符）；仅在无可用图标时回退首字母徽章。已通过离屏浅色/深色与商店应用截图核验。
- [x] **切壳内存增长修复**：定位主因为 `MainWindow.xaml` 预建两套壳导致未加载壳的 `Wpf.Ui.Controls.TitleBar` 永久订阅静态 `ApplicationThemeManager.Changed`（`ChooseShellWindow` 预览壳同理），并补充 `MainWindow`/`PagesView` 事件解绑、`Motion`/`SkyScene`/`ChooseShellWindow` Freezable 冻结及 `App.ApplyEffects` 幂等判断。STA GC 回归测试（20 次 Simple↔Classic 切换 + `ChooseShellWindow`）验证已关闭窗口/ViewModel/壳残留为 `0`、`ApplicationThemeManager.Changed` 订阅增量 `0`。
- [x] **双架构冒烟测试**：`tools/ui-smoke.ps1` 在 `win-arm64` 与 `win-x64` 便携版均返回 `PASS`（`exit=0`）。
- [x] **第三方许可证文本**：[THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md) 已补齐所有随包依赖的 MIT 全文、`FluentCleaner` 声明、`Winapp2.ini`（CC-BY-SA-4.0）与 v0.2 独立借鉴清单；未引用任何 PolyForm Shield（`Winhance`）代码。
- [x] **8 包发布矩阵与校验和**：`tools/publish.ps1 -IncludeInstallerStage -IncludeFrameworkDependent -PackageRelease` 生成 `x64`/`arm64` × 便携/安装 × 自带/`fd` 共 8 包及 `SHA256SUMS.txt`；确认便携版零 Helper 泄漏。
- [x] **Release 工作流**：新增 `.github/workflows/release.yml`（仅 `workflow_dispatch` / `v*` 标签触发，最小只读权限，不自动发布 GitHub Release）。
- [x] **Inno Setup 安装器全生命周期实测（`VM 720` x64 `fd-setup.exe`）**：全新静默安装（`FRESH_EXIT=0`、`FileVersion=0.2.0.0`、文件与三套非英文卫星资源齐全）、安装目录 `C:\ProgramData\openPCManager` 权限加固（已修复并复验 `D:PAI`，仅 `SYSTEM/Administrators` `F` 与 `Users` `RX`，零继承写权限）、原地覆盖升级（`UPGRADE_EXIT=0`、`D:PAI` 保持）与静默卸载（`UNINSTALL_EXE_REMOVED=True`）全部通过。注：自包含版 `pcctl scan`、`Helper --pipe invalid!`（`exit 2`）与 Defender/RDP 探测已于此前 `VM 720` 验证通过；合成 `HKLM` 右键菜单命令因 `*` 通配路径超时未计为通过。

## 仍需人工确认或后续补齐的事项

- [x] **切壳压力测试（`tools/ui-smoke.ps1 -Stress`）**：双架构均返回 **`PASS`（`exit=0`，窗口数始终为 `1`，句柄基本持平）**，修复后增量砍半、最慢切换明显变快：
  - `win-arm64`：修复前 `330 → 631 MB (+301 MB, 最慢 1536 ms)` → 修复后 `320 → 476 MB (+156 MB, 696 → 705 handles, 1 window(s), 最慢 1306 ms)`。
  - `win-x64`（ARM64 模拟）：修复前 `432 → 777 MB (+345 MB, 最慢 2424 ms)` → 修复后 `425 → 619 MB (+194 MB, 777 → 779 handles, 1 window(s), 最慢 1808 ms)`。
  - **零 UIA 纯鼠标点击隔离验证**（`Effects=true` + `DOTNET_GCHeapHardLimit=0x4000000` [64 MB 托管堆上限]，连续 40 次 Simple↔Classic 切换）：`Start 149 MB → 10 次 218 MB → 20 次 208 MB → 30 次 227 MB → 40 次 217 MB`（`-1 MB` 持平，`664 → 669 handles`，`0 OOM`）。确认应用自身切壳泄漏已彻底消除；`-Stress` 剩余增长来自 `UIAutomationCore` 高频 `FindFirst('Descendants')` 期间 WPF 内置 `MS.Internal.Automation.ElementProxy`（`ReferenceType.Strong`）的 COM 提供程序缓存。
- [ ] **真实桌面会话安装版 UAC Helper 端到端测试**：在 RDP 登录后的 `VM 720` 或物理机桌面确认 UAC 弹窗、Defender PUA/云保护/网络保护、全机启动项与右键菜单修改及还原。
- [ ] **真实第三方软件卸载 + 卸载后差异对比实测**：验证主流桌面软件与商店应用的真实卸载流程。
- [ ] **无障碍与多缩放核查**：100% / 150% / 200% DPI 缩放、高对比度与读屏软件（Narrator/NVDA）。
- [ ] **名称与商标核查**：公开前再次确认 “openPCManager” 无商标冲突（接近 Microsoft PC Manager）。
- [ ] **AI 生成图片版权说明**：`Assets/Sky`、`Assets/Steps`、`Assets/Icons` 由模型生成，公开前确认目标分发地区合规性。
- [ ] **代码签名**：首个公开发布后申请 SignPath；获批前在下载页明确展示 `SHA256SUMS.txt` 并说明 SmartScreen 提示。
