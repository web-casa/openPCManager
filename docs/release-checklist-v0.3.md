# openPCManager v0.3.0 发布核查清单

最后更新：2026-12-28。

## 技术与自动化门禁

- [x] **版本号与元数据**：`Directory.Build.props`、`tools/publish.ps1` 与 `tools/installer.iss` 统一升级至 `0.3.0`。
- [x] **M1–M4 核心功能合入**：
  - **M1（`8641d80`）**：大文件发现与经 `ApprovalGate` 审批的安全回收站移动（统一合并至“空间分析”页顶部标签，默认 0 勾选）。
  - **M2（`6585279`）**：三级重复文件检测流水线（`System.IO.Hashing 11.0.1` `XxHash3` + 流式 `SHA-256`、`FileIdentity` 硬链接去重、`FileReader.TryOpenVerifiedRead` 句柄校验）与“每组至少保留 1 份副本”强制约束。
  - **M3（`aa23ed3`）**：`pcctl mcp` stdio 只读 MCP 服务器（`ModelContextProtocol.Core 2.5.0` Apache-2.0，仅引入 `OpenPCManager.Cli`），8 个只读非破坏性工具（`ReadOnlyHint=true, DestructiveHint=false, OpenWorldHint=false`），默认脱敏用户名与完整路径。
  - **M4（`6d139fd`）**：`ECDsa` P-256 SHA-256 签名规则包更新（默认离线 `AllowOnlineRuleCheck = false`、`Winapp2Rules.TryReadStrict` 原始 `[section]` 计数校验、设置页导入/回退 UI）。
- [x] **四语言卫星资源**：`en` / `zh-Hans` / `zh-Hant` / `de` 资源齐全；4 个便携版压缩包均通过审计（`HelperLeaks=0, Missing=0`）。
- [x] **第三方许可证文本**：[THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md) 已补充 `System.IO.Hashing 11.0.1`（MIT）、`ModelContextProtocol.Core 2.5.0`（Apache-2.0）及 `Czkawka`/`fclones` 独立算法借鉴说明；未引用任何 PolyForm Shield（`Winhance`）代码。
- [x] **多模型只读交叉审查（Pass A + Pass B）**：
  - **Pass A**（`a4196f8..6d139fd`，`Core + Windows + Cli`，176 KB，三路 `Codex + Pi DeepSeek + Pi Kimi`，零截断、零解析错误）。
  - **Pass B**（`a4196f8..6d139fd`，`App + ViewModels + Views`，148 KB，双路 `Codex + Pi DeepSeek`，零截断、零解析错误）。
  - **核实修复（18 项 + 计划复审加固）**：`AllowOnlineRuleCheck` 持久化；真实用户会话降级 fail-closed；规则包通配符/敏感路径重叠校验、`MinAppVersion` 校验、15s 响应体超时、同 revision 异 SHA-256 防降级、随机临时文件原子替换；`FileReader.TryOpenVerifiedRead` 收紧 `FileShare.Read`；`RecycleBinMover` 扩展浏览器/用户程序保护前缀与 8.3 短路径展开；`LargeFileScanner`/`DuplicateFileScanner` 溢出修复与进度节流；`ApprovalGate` 恢复 `ApprovedUserFileRecycle` `internal` 构造函数并将 `KeptCopies` 纳入规范化校验与 `TargetsHash` 绑定；`OverlayViewModel` `_lastWasRecycle` 复位与父目录预览；`SpaceView.xaml` 嵌套绑定与切换根目录隐藏陈旧结果；补充 `StageV03M5RegressionTests.cs` 回归测试。
- [x] **编译与测试**：`Release` 构建 **0 警告、0 错误**；单元测试 **503 / 503** 通过。
- [x] **8 包发布矩阵与校验和**：`tools/publish.ps1 -DotNet ... -AppVersion 0.3.0 -IncludeInstallerStage -IncludeFrameworkDependent -PackageRelease` 生成 `x64`/`arm64` × 便携/安装 × 自包含/`fd` 共 8 包及 [SHA256SUMS.txt](../artifacts/release/SHA256SUMS.txt)：
  - `openPCManager-0.3.0-win-arm64-fd-portable.zip`: `DB727C89B694AA7E354C9F20BEE0CBA773BD6D8C271682A847116F892BAB1E2A`（`entries=27, HelperLeaks=0, Missing=0`）
  - `openPCManager-0.3.0-win-arm64-fd-setup.exe`: `6D48ABEBCAF5086D67C1E453FD7272CBA74DBA285F9A8E8538F939EC54B8669E`
  - `openPCManager-0.3.0-win-arm64-portable.zip`: `45AECD4817CA726AB3CD1AF8037C131C485E3272167A14328B59C4CDBEB15929`（`entries=309, HelperLeaks=0, Missing=0`）
  - `openPCManager-0.3.0-win-arm64-setup.exe`: `5C75CFBA79E35C3A06EE22F1CB27A34F36B50C351D66DE7E049E094E6BBD06BB`
  - `openPCManager-0.3.0-win-x64-fd-portable.zip`: `15C8511E865C93F3963BA9A88C6C6E8572D21FBBE4BA0103246CEC0AC501D45F`（`entries=27, HelperLeaks=0, Missing=0`）
  - `openPCManager-0.3.0-win-x64-fd-setup.exe`: `B3A145D5BB2E46AE1BC9F3EE93BCEFDB9A50361C2F9DFB35E60483126A9C6F95`
  - `openPCManager-0.3.0-win-x64-portable.zip`: `196D6F3DC546A80462E20BF6B2A70217ACFFD7D23A7F0171B0367B216C3097F1`（`entries=310, HelperLeaks=0, Missing=0`）
  - `openPCManager-0.3.0-win-x64-setup.exe`: `CDBFA38031F1C8A8EA778C4E4967518FB7705F927C969870225782F9F979BB55`
- [x] **`VM 720`（Windows 11 Enterprise LTSC 2024 x64，自包含版）全链路实机验证**（验证后已回滚 `clean-baseline` 并清理临时目录/HTTP 服务）：
  - **通过实机验证捕获并修复的 3 个真实 Windows 11 `RecycleBinMover` 缺陷**：
    1. `IFileOperationProgressSink` COM IID 修正为 Windows SDK 正确值 `04b0f1a7-9490-44bc-96e1-4296a31252e2`（原误写为 `...3025ea5` 导致 `Advise` 失败、回调未挂载）。
    2. `Advise` 改为严格 fail-closed（失败直接中止跳过，不再调用 `DeleteItem`），并修正 `ShErrors.h` 的 `COPYENGINE_E_RECYCLE_*` 常量为 `0x80270035..0x80270039`（及 `0x8027003A`）。
    3. `PostDeleteItem` 通过显式白名单 `IsRecycledSuccess` 接受 `S_OK (0)` 与 Windows 11 实机返回的 `COPYENGINE_S_DONT_PROCESS_CHILDREN (0x00270008)`（仍拒绝 `0x00270005`、`0x0027000B`、`E_ABORT` 或缺失 `psiNewlyCreated`）。
  - **安装与 ACL**：`FRESH_EXIT=0`、`APP_VER=0.3.0.0`、`pcctl.exe`/`OpenPCManager.Helper.exe`/三套卫星 DLL 齐全、`C:\ProgramData\openPCManager` SDDL 为 `O:BAG:SYD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)`。
  - **`pcctl mcp` 与 `Helper`**：`pcctl.exe mcp --port 8080` 返回 `EXIT=2`、`STDOUT_LEN=0`；实机 stdio JSON-RPC 握手（`openpcmanager-pcctl/0.3.0`，`TOOLS=8, BAD_ANNOT=0, RULES_LEN=21740, STDERR_LEN=0, EXIT=0`）；`OpenPCManager.Helper.exe --pipe invalid!` 返回 `EXIT=2`。
  - **`RecycleBinMover` 实机探针（`rb-probe.exe`，`WHOAMI=nt authority\system`）**：`PROTECTED: Skipped/ProtectedPath (stillExists=True)`、`JUNCTION: Skipped/ReparsePoint (stillExists=True)`、`RECYCLE: Recycled/None (stillExists=False)`、`$I`/`$R` 文件系统配对（`iFile=$IA8IBAZ.bin rSize=65536`）与 `Shell.Application NameSpace(10)`（`sample_recycle_test.bin size=65536`）双重确认 -> `RB_PROBE_PASS (fs=True, shell=True)`，`RB_EXIT=0`。
  - **升级与卸载**：原地静默覆盖升级 `UPGRADE_EXIT=0`（`D:PAI` ACL 保持）；静默卸载 `UNINSTALL_EXIT=0`（`openPCManager.exe` 已移除）。

## 仍需人工确认或后续补齐的事项

- [ ] **双架构交互式界面冒烟（`tools/ui-smoke.ps1`）**：当前为避免抢占用户桌面焦点尚未执行，可在电脑空闲时补跑 `win-x64` 与 `win-arm64`。
- [ ] **规则包正式发布公钥**：当前内置 `ECDsa` 公钥为占位/测试配置，正式对外发布签名规则包前须替换为离线保存的正式发布公钥并留存轮换流程。
- [ ] **Shell `IFileOperation` 路径-句柄 TOCTOU 边界说明**：已通过调用前 `FileReader.Identify`、`TryMoveVerifiedToRecycleBin` 复查、`PreDeleteItem` `TSF_DELETE_RECYCLE_IF_POSSIBLE` 与 `PostDeleteItem` 校验最大限度收敛风险，但受限于 Windows Shell COM 仅接收 `IShellItem` 路径而非开放文件句柄，仍存在极短的内核路径级 TOCTOU 理论上限。
- [ ] **真实桌面会话安装版 UAC Helper 端到端测试**：在 RDP 登录桌面确认 UAC 弹窗及提权修改/还原链路。
- [ ] **代码签名 / SignPath**：首个公开发布后申请 SignPath；获批前在下载页明确展示 `SHA256SUMS.txt` 并说明 SmartScreen 提示。
- [ ] **推送与发版标签**：本地 6 个 v0.3 提交尚未推送至 `origin/main`，亦未创建 `v0.3.0` 标签。
