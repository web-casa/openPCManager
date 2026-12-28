# 交接说明

最后更新：2026-12-28。接手开发先读本页，再读 [v0.4-plan.md](v0.4-plan.md)。本机专用信息（工具路径、评审脚本、密钥文件位置）在 `docs/local/notes.md`，该目录不提交到仓库。

## 现状

openPCManager：开源的 Windows 11 电脑管家（C# / .NET 11 / WPF / WPF-UI，GPL-3.0-or-later，x64 和 ARM64），有“简约”和“经典”两套界面（经典顶部栏固定单行 10 个标签）。

**`v0.3.0`（`2f7da2d`）已完成双架构 `ui-smoke.ps1`、`VM 720` 全链路实机验证并推送。v0.4 M1（`5836783`）与 M2（`9098dc7`）已在本地提交（未推送），M3 进行中。** 当前规则库共 **80 条**（23 条自写 + 57 条逐字审核 Winapp2.ini，版本 `5`），涵盖安全驾驶舱与加固、低风险真实清理与签名规则包、空间地图/大文件/重复文件（回收站安全删除）、默认离线网络诊断与可逆修复、免驱动硬件健康监控（零第三方内核驱动，安装版按需只读 S.M.A.R.T. Helper）、托盘与弹窗守护、右键菜单管理、增强卸载与卸载后差异扫描、以及 10 个严格只读 `pcctl mcp` 工具。

代码状态：公开仓库 <https://github.com/web-casa/openPCManager>（`main`），远端停留在 `v0.3.0`（`2f7da2d`），v0.4 提交均在本地，**未经同意绝不推送**。已配置 `.github/workflows/ci.yml` 与 `packaging/winget/` 清单模板。

### 哪些是真的，哪些是示例数据

| 部分 | 数据 |
|---|---|
| 首页体检评分与模块概览 | **真实**（非 `--scan-root` 模式下由本机磁盘、扫描结果、后台进程、启动项、软件和残留汇总计算） |
| 安全驾驶舱（“安全”页） | **真实**（Defender PUA 开关仅在安装版经 Helper 执行，原状态存入 `%ProgramData%\openPCManager\pua-backup`） |
| 清理页、方案对比页、操作记录 | **真实**（普通用户真实模式仅开放 `Risk.Low` 规则；`--scan-root` 严格限定临时测试目录） |
| `pcctl scan` / `clean inspect` / `plan` / `mcp` | **真实**，只读（10 个 MCP 工具，永不能批准或执行） |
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

**设计写了但代码还没做到**（阶段 3 必须先补）：

- `ApprovalGate` 只保证“提出后批准一次”，**没有绑定快照内容哈希，也没有有效期**。`ScanSnapshot.ContentHash()` 已实现但只在测试里用。
- `ApprovalGate` 的受保护项检查和 `Planner.IsSelectedByDefault` 只认示例数据里的编号。真实扫描的默认勾选在 `ScanSession`，受保护项由 `Planner.FromSelection` 拒绝。
- 快照读回**不检查**链接和文件年龄，要在删除前对着磁盘复查。

**没有验证过的：**

- 接入 Winapp2 规则之后没有跑过屏幕上的点击测试。
- 打开计划文件的选择框没有实际点过；没有通过界面扫描过真实用户目录。
- 各软件的缓存目录没有在装有该软件的电脑上逐一核对。
- x64 只在 ARM64 上模拟运行过；模拟运行时反复切换界面内存增长（369 → 458 MB），原因未查。
- 高对比度、读屏软件、其他缩放比例、装有第三方杀毒软件的电脑。
- 提交 `1591164`（网络路径下的快照校验）没有单独再评审。
- [测试策略](testing.md)里计划在阶段 2 加的属性测试（FsCheck）没有做，目前是随机损坏输入的测试。

**公开发布前要处理：** 名称重名与商标检查；各依赖许可证全文是否随包齐全；繁体中文和德语；经典界面用词、写死的示例统计、未完成页面的隐藏（[评审记录](reviews/2026-12-26-codex-astra.md) L02、L03、L06）；`--screenshot` 会覆盖同名文件。

## 文档索引

| 文档 | 内容 |
|---|---|
| [next-steps.md](next-steps.md) | 下一步开发计划和待决定事项 |
| [development-plan.md](development-plan.md) | 目标、决策、架构、安全规则、阶段与完成标准 |
| [background.md](background.md) | 起因、需求演变、关键取舍 |
| [progress.md](progress.md) | 每一步做了什么、查了什么 |
| [research.md](research.md) | 同类项目与技术调研 |
| [tech-stack.md](tech-stack.md)、[conventions.md](conventions.md)、[testing.md](testing.md)、[rules.md](rules.md) | 技术栈、规范、测试、清理规则 |
