# openPCManager v0.4.0 发布核查清单

最后更新：2026-12-28。

## 技术与自动化门禁

- [x] **版本号与元数据**：`Directory.Build.props`、`tools/publish.ps1`、`tools/installer.iss` 与 `StageV04M3Tests.cs` 统一升级至 `0.4.0`（本地提交 `579a45f`）。
- [x] **M1–M3 核心功能合入（本地分支，待推送）**：
  - **M1（`5836783`）**：导航重组（`清理` 枢纽合并垃圾清理与空间分析、`更多` 归拢残留治理/操作记录/弹窗拦截/右键菜单、新增顶级 `网络` 入口）与网络诊断驾驶舱（`DnsClient 1.8.0` Apache-2.0，默认纯离线零外发包，显式分层连通性探测，活动 TCP/UDP 连接筛选，经 `ApprovalGate` 审批的可恢复 DNS 刷新与 HKCU 代理禁用/还原）。
  - **M2（`9098dc7`）**：免驱动硬件健康驾驶舱（`Hardware.Info 110.0.0.1` MIT，零第三方内核驱动，标准用户 `MSFT_PhysicalDisk` 与 `IOCTL_BATTERY_QUERY_INFORMATION`，安装版按需经 `OpenPCManager.Helper` 单次只读 `ReadStorageReliability = 13` 读取 `MSFT_StorageReliabilityCounter` / NVMe Health Log `0x02`，经典界面 10 标签在 `960×620` 单行完整显示）。
  - **M3（`835748a`）**：内置精选规则库从 **64 → 80**（`ScanRules.Version = "5"`、`RulePackPolicy.BuiltInRevision = 5`，含 6 条自研与 10 条逐条审校的 Winapp2 条目）；新增独立离线 ECDSA P-256 签名工具 `tools/rulepack-sign.cs` / `tools/rulepack-sign.ps1`（拒绝将私钥写入仓库）；只读 `pcctl mcp` 工具由 **8 → 10**（`0.4.0`，新增 `get_network_status` 与 `get_hardware_health` 并强化静态反射防回归）；补齐高对比度选中 tab 边框与 `packaging/winget/` `0.4.0` 清单模板（未提交）。
- [x] **多模型只读交叉审查（Pass A + Pass B，`2f7da2d..579a45f`，待提交）**：
  - **Pass A（`Core + Windows + Cli + tools`，零截断、零解析错误）**：三路 `Codex + Pi DeepSeek + Pi Kimi` 均 `complete`。
    - 报告：[Codex](file:///C:/Users/ivmm/.cache/codex-review/openPCManger-20261228-124003-default-base-0e37ed14.md)、[DeepSeek](file:///C:/Users/ivmm/.cache/pi-review/openPCManger-20261228-124005-deepseek-v4.1-flash-base-9ec3c377.md)、[Kimi](file:///C:/Users/ivmm/.cache/pi-review/openPCManger-20261228-124005-kimi-k3.2-flash-base-2ea43764.md)。
  - **Pass B（`App/ViewModels + App/Views + App.xaml.cs + Pages.cs + Art.cs`，零截断、零解析错误）**：双路 `Codex + Pi DeepSeek` 均 `complete`。
    - 报告：[Codex](file:///C:/Users/ivmm/.cache/codex-review/openPCManger-20261228-124003-default-base-d2b6734f.md)、[DeepSeek](file:///C:/Users/ivmm/.cache/pi-review/openPCManger-20261228-124005-deepseek-v4.1-flash-base-41bdbbfc.md)。
  - **已证伪的 2 项误报（对照微软文档与 Windows 11 实机核实，未修改正确代码）**：
    1. **Kimi P1-1（`MSFT_PhysicalDisk.HealthStatus` 映射）**：经 Windows 11 CIM（`ValueMap: 0 1 2 5`）与 `learn.microsoft.com` 实测确认 **`0=Healthy, 1=Warning, 2=Unhealthy, 5=Unknown`**，现有代码正确。
    2. **Kimi P1-2（`STORAGE_PROTOCOL_SPECIFIC_DATA` 偏移）**：经 `learn.microsoft.com` 核实 `FIELD_OFFSET(STORAGE_PROPERTY_QUERY, AdditionalParameters) = 8`、`sizeof(STORAGE_PROTOCOL_SPECIFIC_DATA) = 40`、`ProtocolDataOffset = 40` 自偏移 `8` 起算（`logStart = 8 + 40 = 48`），现有代码正确。
  - **已核实并修复的问题（P1 + P2）**：
    - **Core**：`NetworkModels.cs`（新增 `HostsSnapshot.SuspiciousTotal`、`IsListening` 覆盖 `UDPv6`）；`NetworkPolicy.cs`（IPv6 字面量先于 `:` 校验、超 `MaxHostsEntries=500` 后仍累计全部可疑 hosts 条目）；`NetworkFixEngine.cs`（`finally` 中 `RecordFinish` 容错，避免日志异常掩盖已完成的网络修复）；`HardwarePolicy.cs`（`HasDeepStorageData = matchedCount > 0`、`NormalizeWearPercent` 按 NVMe 规范接受 `0..255`）。
    - **Windows**：`NetworkRepairManager.cs`（重新禁用活动代理时刷新备份避免陈旧配置覆盖；`RestoreUserProxy` 恢复前核验 HKCU 仍处于禁用状态，若被外部改动则返回 `VerifyFailed` 且不删备份）；`HardwareReader.cs`（显存查询 `ControlSet001` → `CurrentControlSet`、修正 `MSFT_PhysicalDisk.OperationalStatus` CIM 映射并兼容 `string[]`）；`RulePackManager.cs`（User-Agent 动态读取程序集版本号）。
    - **Cli**：`ReadOnlyPcctlService.cs`（`Guard` 扩展捕获 `COMException`、`Win32Exception`、`InvalidOperationException`、`PlatformNotSupportedException`、`SecurityException`，仅返回异常类型名）。
    - **App**：`App.xaml.cs`（修复 Pass B DeepSeek `[P2-1]` fail-closed 顺序缺陷：`_executeNetworkFix`/`_hasUserProxyBackup` 改为与回收站执行器一致的 `_testSpaceRoot is null && _executeClean is not null && _journal is not null` 门控；截图模式保留同步 `EnsureLoaded()`）；`MainViewModel.cs`（先切换 `CurrentPage` 再异步触发 `EnsureLoadedAsync()`，避免 UI 线程阻塞）；`HardwareViewModel.cs`（维护未合并 `_baseSnapshot` 防止重测残留旧告警或已消失盘遥测、`HasDeepStorageData` 保持真实而 `_deepProbeAttempted` 驱动 `Unsupported` 文案、后台 `RefreshAsync` + 单调序号 `_loadSeq` + `IsLoading` 防并发竞态、损耗 `>100` 钳制显示 `0%` 剩余寿命）；`NetworkViewModel.cs`（`DisableProxy` 对 `null` 传 `""` 作为期望值校验、`RunProbeAsync` 兜底捕获异常并显示 `ProbeError`、后台 `RefreshAsync` + `EnsureLoadedAsync(maxAge)` + 单调序号 `_loadSeq` + `IsLoading`）；`NetworkView.xaml.cs`（重新显示页面且快照超过 10s 时异步离线刷新）。
    - **Tools**：`tools/rulepack-sign.cs`（`keygen` 拒绝相同 priv/pub 路径、使用 `FileMode.CreateNew` 防静默覆盖、公钥写入失败时回滚私钥，并在 Windows 上收紧私钥 ACL 仅允许当前用户/SYSTEM/Administrators）。
    - **回归测试**：新增 `tests/OpenPCManager.Tests/StageV04M4RegressionTests.cs`（14 项测试用例：10 个 Fact + 4 组 Theory；按安全规范不在宿主机单元测试中写入真实 HKCU 注册表）。
- [x] **编译与测试**：`Release` 构建 **0 警告、0 错误**；单元测试 **554 / 554** 通过（0 失败、0 跳过）。
- [x] **双架构交互式界面冒烟（`tools/ui-smoke.ps1`）**：基于 `artifacts/v0.4.0/` 的 `win-arm64` 与 `win-x64` 便携版顺序实测均返回 **`PASS`（`exit=0`）**，覆盖首启选壳、经典/简约安全中心、CleanupHub/扫描与工作台、加速/启动项/卸载/更多（残留与历史）/网络/硬件、方案对比、键盘导航（`Ctrl+K` / 方向键 / `Enter` / `Esc` / 焦点恢复）与设置/扫描结果跨重建持久化（全程未触碰运行中的 `PID 8236` 实例）。
- [x] **8 包发布矩阵与便携版审计**（因本机存在正在运行的 `PID 8236` 实例 `artifacts\win-arm64\openPCManager.exe`，未结束或覆盖该目录，改用 `-Out artifacts\v0.4.0` 独立输出）：
  - `openPCManager-0.4.0-win-arm64-fd-portable.zip`: `D4B3E58993884292F0EC27DB744B1AA0414A3F3D313DA84228204C1F3D1CE4BD`（`entries=35, HelperLeaks=0, Missing=0`）
  - `openPCManager-0.4.0-win-arm64-fd-setup.exe`: `B3A2BD5BBE155DCA2F0100AFA4E1C5B429B7D5B36F7351A78AAF09C0BA45B994`
  - `openPCManager-0.4.0-win-arm64-portable.zip`: `FEE1459E2F763BC14AC8E2B9C0E03B9CF6C2AC8161BAF7DA451165A62ED10604`（`entries=312, HelperLeaks=0, Missing=0`）
  - `openPCManager-0.4.0-win-arm64-setup.exe`: `0CCCC65BA9772BA1FD7F0175CFB5FDD3ED400EF491C68B7DBBDE3D442025BCF6`
  - `openPCManager-0.4.0-win-x64-fd-portable.zip`: `55FEA6244F34F0D63E9BD4BAD34A3C84B4C6728E47B82FED65BA578B52459078`（`entries=35, HelperLeaks=0, Missing=0`）
  - `openPCManager-0.4.0-win-x64-fd-setup.exe`: `6D899005A73459CF6B4ED626FCD9BE7C3B1980AE38C993AC63C35C0D68C11057`
  - `openPCManager-0.4.0-win-x64-portable.zip`: `E8401C34D3F5B917D6E04F6F253120359C9DA2C47ED595E84C16B07668C65FCB`（`entries=313, HelperLeaks=0, Missing=0`）
  - `openPCManager-0.4.0-win-x64-setup.exe`: `0428762E74581C154C84CD8595434A4E53BB012D8ACE271563CE409B6F9E5B82`
  - 校验清单：[SHA256SUMS.txt](../artifacts/v0.4.0/release/SHA256SUMS.txt)。
- [x] **`VM 720`（Windows 11 x64，M3 阶段）实机验证**（验证后已回滚 `clean-baseline` 并清理 `/tmp/opcm-v04` 与 HTTP 服务）：
  - 安装与卸载：`FRESH_EXIT=0`、`D:PAI` ACL 正常、`UNINSTALL_EXIT=0`。
  - `pcctl mcp` 10 工具 JSON-RPC 实测（`openpcmanager-pcctl/0.4.0`）：`get_network_status`（`ADAPTERS=1 ESTAB=57 LISTEN=37`）、`get_hardware_health`（`HEALTH=healthy CPU=QEMU Virtual CPU version 2.5+ CORES=4/4`，无用户名泄漏）。
  - `OpenPCManager.Helper.exe --pipe invalid!` 返回 `EXIT=2`。
  - 硬件 CIM：`MSFT_PhysicalDisk` 返回 1 块虚拟盘（`Health=0`）；`MSFT_StorageReliabilityCounter` 返回 0 条（虚拟盘如实标注不支持）。
  - 注：M4 新增的 `NetworkRepairManager` HKCU 冲突保护/备份刷新修复按安全规则未在宿主机单元测试中执行真实注册表写入，现已通过代码审查与编译验证。

## 仍需人工确认或后续补齐的事项

- [ ] **真实桌面会话安装版 UAC Helper 端到端交互测试**：在 RDP 登录桌面确认 UAC 弹窗、深度磁盘体检及网络代理禁用/还原（含冲突保护）链路。
- [ ] **正式规则包签名公钥**：正式对外发布签名规则包前须用离线保存的正式 ECDSA P-256 公钥替换占位配置。
- [ ] **代码签名 / SignPath**：获批前在下载页明确展示 `SHA256SUMS.txt` 并说明 SmartScreen 提示。
- [ ] **WinGet 清单模板 SHA-256 回填**：GitHub Release 上传 `0.4.0` 产物后，再回填 `packaging/winget/` 中的 `REPLACE_WITH_SHA256_*` 占位符并视需要提交 PR。
