# 交接说明

最后更新：2026-12-29。接手开发先读本页，再读 [roadmap.md](roadmap.md)。本机专用信息（工具路径、评审脚本、密钥文件位置）在 `docs/local/notes.md`，该目录不提交到仓库。

## 现状

**OpenPCManager（开放电脑管家）**：开源的 Windows 11 电脑管家（C# / .NET 11 / WPF / WPF-UI，**GPL-3.0-or-later**，x64 和 ARM64），有“简约”和“经典”两套界面（经典顶部栏固定单行 10 个标签）。内部可执行文件名、数据目录（`%LocalAppData%\openPCManager`、`%ProgramData%\openPCManager`）、`ProductName`、`UserAgent` 与 WinGet `PackageIdentifier` 保持 `openPCManager` / `WebCasa.openPCManager` 以保证兼容性。

**`v0.6.0` 核心与生态增强已完成本地开发与验证。** 除 M1–M3 外，已完成：多套主题风格框架（[theming-guide.md](theming-guide.md)，供 Claude Code 继续补图与扩主题）、设计稿 `#9` 托盘小面板与可关闭悬浮条、「更多」页开源鸣谢与 `openpcmanager.com` / `web.casa`、中文双分辨率换行走查修复，以及 Microsoft Store MSIX 打包基建（`53660AlanM.openpcmanager` / Store ID `9N115CJ0V05T`，见 [packaging/msix/README.md](../packaging/msix/README.md)）。

**Microsoft Store 已上架**（2026-12-31 确认）：<https://apps.microsoft.com/detail/9N115CJ0V05T>。线上官网 `openpcmanager.com` 对应 `website-fluent/`（Cloudflare，配置在 `website-fluent/cloudflare.config.ts`）。

**`v0.7.0` 故障诊断向导与开发者增强全批次已完成本地开发与验证。** 包括：故障诊断向导与自动脱敏 HTML/Markdown/JSON 报告导出（`Page.Diagnostics`，区分未检查/无权限/部分状态）、只读开发者环境与 WSL/Docker `.vhdx` 及可重建缓存分析中心（`Page.DevEnv`，「更多」页对称 2×4 网格）、WinGet 忽略指定版本持久化/运行中进程提示/软件清单导出（MD/CSV/JSON）、全局任务中心状态胶囊（经典底部栏与简约侧栏弹窗），以及经 Codex 独立方案审查修正后的**开机耗时历史趋势**（`Page.Startup` 第 2 标签）与**应用空间占用关联**（`Page.Space` 第 6 标签，独立只读路径策略 + Win32 PFN 解析 + 全局硬链接去重）。另已完成 9 套完整内置主题风格（`45e45f3`）与外部主题包修复（`88368a8`）。

代码状态：公开仓库 <https://github.com/web-casa/openPCManager>（`main`）。`origin/main` 与 `v0.5.0` 标签仍在 `bd76fa6`；**`v0.5.1`、`v0.6.0` 与 `v0.7.0` 所有提交目前仅在本地，未推送、未打标签。** 已配置 `.github/workflows/ci.yml` 与 `packaging/winget/` 清单模板。

### 哪些是真的，哪些是示例数据

| 部分 | 数据 |
|---|---|
| 首页体检评分与模块概览 | **真实**（非 `--scan-root` 模式下由本机磁盘、扫描结果、后台进程、启动项、软件和残留汇总计算） |
| 安全驾驶舱（“安全”页） | **真实**（4 标签：`安全概览 \| 病毒查杀 \| 防护加固 \| 安全审计`；PUA/ASR/CFA 等系统级策略仅在安装版经 Helper 执行并可回滚，便携版严格只读） |
| 清理页、方案对比页、操作记录 | **真实**（普通用户真实模式仅开放 `Risk.Low` 规则；`--scan-root` 严格限定临时测试目录） |
| `pcctl scan` / `clean inspect` / `plan` / `mcp` | **真实**，只读（16 个 MCP 工具，`0.6.0`，永不能批准或执行） |
| 清理枢纽、网络诊断、硬件健康 | **真实**（网络默认纯离线，硬件零第三方内核驱动） |
| 加速、启动项、软件卸载、残留治理 | **真实**（全机启动项/残留/服务仅禁用需安装版 Helper；卸载绝不经 Helper 且提权态禁用） |
| 大字报告（非清理页）与向导示例模式 | 仅在 `--scan-root` 测试目录或无读取器单元测试中使用固定示例数据 |

界面设计已确认。语言支持 English、`简体中文`、`繁體中文`、`Deutsch`。

## 代码地图

依赖方向：`App → Windows → Core`。

| 位置 | 内容 |
|---|---|
| `src/OpenPCManager.Core/Scan/` | `Scanner`（扫描与规则范围判断 `Reaches`）、`ScanModel`（规则、快照、内容哈希）、`SnapshotStore`（保存与读回校验）、`PlanFile`（打开 pcctl 计划）、`ScanRules`（8 条自写规则）、`ScanSession` |
| `src/OpenPCManager.Core/ApprovalGate.cs`、`Planning.cs` | 批准入口和清理方案 |
| `src/OpenPCManager.Core/Cleanup.cs`、`SampleLists.cs`、`HealthSnapshot.cs` | **示例数据**，接入真实功能时逐步替换 |
| `src/OpenPCManager.Windows/` | `FileReader`（只读，不跟随链接）、`RuleCatalog`（全部 27 条规则）、`Winapp2Rules`（逐行检查后转换）、`Rules/winapp2-reviewed.ini`、`SecurityReader`、`SystemMeter` |
| `src/OpenPCManager.App/` | 界面。两个外壳 `Views/SimpleShell`、`ClassicShell` 共用 `ViewModels/`；`OverlayViewModel` 是确认与预览对话框 |
| `src/OpenPCManager.Cli/` | `pcctl` |
| `tests/OpenPCManager.Tests/` | xunit.v3 |
| `third_party/FluentCleaner` | 子模块，固定提交 `b222001`，只编译读取 Winapp2 的 5 个源文件，不修改 |
| `tools/` | 发布、界面点击测试、截图、图片素材脚本 |

## 构建与运行

```powershell
git submodule update --init
dotnet build openPCManager.slnx
dotnet test --solution openPCManager.slnx
powershell -ExecutionPolicy Bypass -File tools/publish.ps1     # artifacts/<架构>/
```

开发参数见 [README](../README.md)。最常用：`--screenshot <png>` 在屏幕外渲染，不打扰使用电脑的人；`--scan-root <目录>` 只扫描构造的目录。

## 不能破坏的约束

1. **先扫描，再生成方案，用户批准后才执行。** 所有改动经同一个批准入口。`pcctl`、AI 和开发参数不能批准或执行。
2. **不跟随** 联接、符号链接和挂载点；不打开云端占位文件。
3. **规则只碰缓存和日志。** 聊天记录、登录状态、书签、历史、设置、扩展、源代码、收到的文件一律不碰。规则里有一行读不懂就整条停用；新增条目按[规则记录](rules.md)的步骤逐行审核。
4. **外部文件只当建议。** 计划文件只认扫描编号和项目编号；快照读回时核对用户、规则、目录和每个文件是否在规则范围内。
5. **默认输出和错误信息不含用户名和完整路径。**
6. **测试只用自动创建的目录**，绝不拿真实用户目录当样本。注册表、服务、计划任务的写操作只在虚拟机或 Windows 沙盒里测试。
7. 不做假功能：不强制释放内存，不显示虚构的提速百分比，不用吓人的文案。
8. 经典界面不使用 360 的名称、图标或任何素材。
9. 未经同意不推送、不发布版本、不另建仓库、不申请证书、不开通付费资源。仓库是公开的，提交里不能出现密钥、本机路径和用户数据。

## 工作方式

- 用中文交流。
- 界面改动和阶段切换先给负责人确认（[开发规范](conventions.md)：未经确认不进入下一阶段）。
- 较大的改动做独立评审；评审意见要对照源码核实后再改，不照单全收。
- 报告结果时说明哪些检查没有做。
- 提交者 WebCasa `<contact@web.casa>`，提交说明用英文。

## 已知缺口和未验证项

- **真实桌面会话安装版 UAC Helper 端到端交互测试**：需要在 RDP 登录桌面实测 UAC 弹窗、深度磁盘体检及提权修改/还原链路。
- **`Pi DeepSeek / Pi Kimi` 交叉安全审查**：`v0.5.1` 轮次请求 `opencode.hicyou.de:443` 超时未返回正文，待网关恢复后可补跑增量复审。
- **产品图标选型**：已完成，已选用 `#03` 并替换为 7 帧多分辨率 `src/OpenPCManager.App/Assets/AppIcon.ico`。
- **正式规则包签名公钥**：对外发布在线签名规则包前，须用离线生成的正式 ECDSA P-256 公钥替换内置占位配置。
- **代码签名 / SignPath**：获批前在下载页明确展示 `SHA256SUMS.txt` 并说明 SmartScreen 提示。
- **WinGet 官方源提交**：GitHub Release 上传 `0.4.0` 产物后，回填 `packaging/winget/` 中的 SHA-256 占位符。
- **无障碍与多环境真机测试**：高对比度实机切换、读屏软件实际朗读、多缩放比例、第三方杀毒软件拦截场景及 x64 实机验证仍待补齐。

## 文档索引

| 文档 | 内容 |
|---|---|
| [next-steps.md](next-steps.md) | 下一步开发计划和待决定事项 |
| [development-plan.md](development-plan.md) | 目标、决策、架构、安全规则、阶段与完成标准 |
| [background.md](background.md) | 起因、需求演变、关键取舍 |
| [progress.md](progress.md) | 每一步做了什么、查了什么 |
| [research.md](research.md) | 同类项目与技术调研 |
| [tech-stack.md](tech-stack.md)、[conventions.md](conventions.md)、[testing.md](testing.md)、[rules.md](rules.md) | 技术栈、规范、测试、清理规则 |
