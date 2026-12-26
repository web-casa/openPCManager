# 技术栈

最后更新：2026-12-26（阶段 2，引用 FluentCleaner 解析器与 Winapp2 规则）。版本号取自工程文件和锁文件；标为“计划”的部分**尚未实现**。

## 总览

| 层面 | 选型 |
|---|---|
| 语言与运行时 | C# 15、.NET 11（SDK 11.0.101，`rollForward: latestFeature`） |
| 界面框架 | WPF |
| 控件与主题 | WPF-UI 4.3.0 |
| MVVM | CommunityToolkit.Mvvm 8.4.2 |
| 目标系统 | Windows 11 24H2（26100）及以上 |
| 架构 | win-x64、win-arm64 |
| 许可证 | GPL-3.0-or-later |

目前程序启动时**不检查**系统版本，最低版本只是支持范围的约定。

## 工程结构

```text
openPCManager.slnx
├─ src/OpenPCManager.Core   net11.0          扫描规则与扫描器、快照、清理方案、批准、设置、示例数据；不依赖 WPF
├─ src/OpenPCManager.Windows net11.0-windows Windows 适配层：防护状态、资源占用、文件读取（只读）
├─ src/OpenPCManager.App    net11.0-windows  界面；输出 openPCManager.exe
├─ src/OpenPCManager.Cli    net11.0-windows  只读命令行；输出 pcctl.exe
├─ tests/OpenPCManager.Tests net11.0-windows  引用 Core、Windows、App 和 Cli
├─ third_party/FluentCleaner                 git 子模块，固定提交；只编译其中 8 个源文件
├─ tools/                                    界面测试、截图和素材脚本（PowerShell 5.1，生成图片用 Node）
└─ docs/、design/                            文档与界面稿
```

依赖方向是 `App → Windows → Core` 和 `App → Core`。Core 定义接口和判断规则，Windows 层只负责读取。

## 构建配置

| 配置 | 位置 |
|---|---|
| 可空引用类型、隐式 using、警告视为错误 | `Directory.Build.props` |
| 版本号 `0.1.0-dev`、目标架构、启用锁文件 | `Directory.Build.props` |
| NuGet 版本集中管理 | `Directory.Packages.props` |
| SDK 版本与测试运行器 | `global.json` |
| 继承启动者权限（`asInvoker`，不主动提权）、每显示器 DPI 感知（`PerMonitorV2`） | `src/OpenPCManager.App/app.manifest` |

## 依赖

### 随应用分发

| 组件 | 版本 | 许可证 | 用途 |
|---|---|---|---|
| .NET 运行时与 WPF | 11.0 | MIT | 自带运行时的发布版包含 |
| WPF-UI | 4.3.0 | MIT | Fluent 控件、主题、标题栏、图标字体 |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | 属性通知与命令的源码生成 |
| System.Management | 11.0.1 | MIT | 读取 Defender 的 WMI 接口 |
| Fluent UI System Icons | 随 WPF-UI | MIT | 功能图标 |
| FluentCleaner.Core（部分源文件） | 提交 `b222001` | MIT | 读取 Winapp2 格式、检测软件是否安装 |
| Winapp2（审核过的条目） | 同上提交附带的副本 | CC-BY-SA-4.0 | 清理规则数据 |

### 仅测试

| 组件 | 版本 |
|---|---|
| xunit.v3 | 4.0.4 |
| xunit.runner.visualstudio | 4.0.2 |
| Microsoft.NET.Test.Sdk | 18.13.0 |

测试依赖会间接引入遥测组件（`Microsoft.Testing.Extensions.Telemetry`），它们不进入发布版。开发时设置 `DOTNET_CLI_TELEMETRY_OPTOUT=1`。

许可证声明见 [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)。

## 应用内部实现

| 主题 | 做法 |
|---|---|
| 界面模式 | 简约、经典两个外壳，共用 ViewModel |
| 切换语言、外观、界面 | 重建主窗口 |
| 多语言 | `.resx` 资源 + `{l:T Key}` 标记扩展；现有英文、简体中文；`pseudo` 伪语言检查长文本 |
| 设置存储 | `System.Text.Json`，`%LocalAppData%\openPCManager\settings.json`，先写临时文件再替换 |
| 执行路径 | 所有流程经 Core 的 `ApprovalGate`（提出 → 批准一次）后模拟执行；向导以提问页代替确认框 |
| 动效 | WPF 动画（`Motion.cs`），遵从 Windows 动画设置 |
| 磨砂玻璃 | `BlurEffect` 模糊背景（`Glass.cs`），遵从透明度和高对比度设置 |
| 颜色 | `Palette.cs` 统一定义深浅两套和高对比度映射，启动时写入应用资源 |

**自绘控件**在 `Controls/`：`SkyScene`（天空，随天气和昼夜切换）、`SunPath`（分数即太阳高度）、`TilePanel`（自适应卡片）、`Sparkline`（近一分钟曲线）、`ShareBar`、`SlidingMarker`（导航选中块）、`FadePicture`、`PageHeader`、`Chip`。

**素材：** 6 张天空、4 张步骤图（JPEG，约 1.2 MB）和 11 个图标（PNG，约 0.3 MB），由 gpt-image-2.5 生成，提示词在 `design/art`；应用图标由脚本绘制。应用运行时不联网。

没有使用依赖注入容器、数据库、网络请求或后台服务。

## 扫描

| 主题 | 做法 |
|---|---|
| 读取 | `FileReader` 用不带读写权限的句柄取卷序列号、文件 ID 和链接数；不打开云端占位文件，不进入联接和符号链接 |
| 数据 | 不可变快照带内容哈希；方案记录扫描编号和整数字节 |
| 规则 | 自写规则在 Core，Winapp2 条目由 `Winapp2Rules` 转换：解析用 FluentCleaner，外层逐行检查，有一行不认识就停用整条；见[规则记录](rules.md) |
| 会话 | `ScanSession` 独立于窗口，切换语言或界面不重新扫描 |
| 交换 | 界面扫描后保存快照，pcctl 按扫描编号读取；JSON 由 `docs/schema/pcctl.schema.json` 描述；界面打开 pcctl 的计划文件时只认扫描编号和项目编号（`PlanFile`） |

## 安全驾驶舱读取的接口

| 内容 | 接口 |
|---|---|
| 杀毒软件列表、安全中心结论 | `IWSCProductList`、`WscGetSecurityProviderHealth` |
| Defender 状态、设置、拦截记录 | WMI `root\Microsoft\Windows\Defender` |
| SmartScreen、UAC、安全启动、远程桌面 | 注册表（只读） |
| 最近一次系统更新 | `Microsoft.Update.AutoUpdate` |
| 处理器、内存、磁盘、网速 | `GetSystemTimes`、`GlobalMemoryStatusEx`、`DriveInfo`、`NetworkInterface` |

每一项单独读取，失败记为“读不到”。页面可见时每秒采样一次资源占用。能打开的 Windows 设置页是代码里固定的几个地址。

## 测试与发布

| 项目 | 做法 |
|---|---|
| 单元测试 | xunit.v3，运行在 Microsoft.Testing.Platform 上；覆盖 Core、主要 ViewModel 流程和语言资源一致性；一项在本机只读执行真实读取 |
| 界面测试 | `tools/ui-smoke.ps1`：Windows UI Automation 点击 + 真实按键，`-Stress` 反复切换界面；详见[测试策略](testing.md) |
| 截图检查 | 内置 `--screenshot`；玻璃效果用 `tools/capture-window.ps1`，成批检查用 `tools/capture-sheet.ps1` |
| 发布 | `tools/publish.ps1`（`dotnet publish --self-contained`，程序和 pcctl 同一目录），未裁剪（WPF 不支持），arm64 约 157 MB、x64 约 147 MB |

新的业务逻辑应放在 Core，ViewModel 只负责展示和转发用户选择。

## 计划中（尚未实现）

| 内容 | 阶段 |
|---|---|
| 隔离区与操作审计 | 3 |
| 按需提权的 Helper、安装程序（工具未选定） | 4 |
| 不自带运行时的发布包 | 4–5 |
| 繁体中文、德语 | 6 |
| GitHub Actions、SignPath 签名 | 创建仓库和公开发布前另行确认 |
| MCP | v0.3 |

阶段划分见 [开发方案](development-plan.md)，选型理由见 [调研记录](research.md)。
