# openPCManager

开源的 Windows 11 电脑管家（C# / .NET 11 / WPF / WPF-UI，GPL-3.0-or-later），提供“简约”和“经典”两套界面、四语言（English / 简体中文 / 繁體中文 / Deutsch），原生支持 **x64** 与 **ARM64**。

## 当前版本：v0.2.0

- **安全驾驶舱与系统加固**：读取杀毒软件、防火墙、PUA 防护、SmartScreen、UAC、系统更新等状态与 Defender 拦截记录；支持一键调用 Defender 快速/全盘/自定义查杀；提供精选家用电脑系统加固清单（先备份真实原值，支持逐条恢复，非 DWORD 注册表值拒绝覆盖）。
- **安全清理（64 条规则）**：17 条自写规则 + 47 条逐字审核的 Winapp2.ini 规则，支持 `ExcludeKey`；扫描 → 方案 → 一次性审批（`ApprovalGate`）→ 文件句柄身份校验与删除；拒绝重解析点与云端占位文件；真实模式默认仅开放 `Risk.Low` 规则，保留 30 天隔离区与操作日志。
- **只读磁盘空间地图（Treemap）**：按真实字节占比可视化大目录 Top 排行（硬链接去重、每目录有界 Top-12、不跟随联接、不打开云端占位），可一键跳转清理页。
- **系统托盘与弹窗守护**：轻量托盘快捷面板（默认关闭“最小化到托盘”）；用户态窗口观察（无驱动、无注入），默认仅记录来源进程与证据，经用户批准后才按进程/窗口类温和发送 `WM_CLOSE`，无条件保护大型主窗口。
- **加速与启动项**：优雅关闭后台程序组（不强杀）；当前用户启动项可逆禁用与恢复（系统级操作仅限安装版 Helper）。
- **深度右键菜单管理**：覆盖 5 类资源管理器位置，采用非破坏 `LegacyDisable` 禁用并先备份后修改，可随时恢复。
- **增强软件卸载与卸载后残留对比**：调用软件自带卸载器或 `Remove-AppxPackage`（普通权限，绝不经 Helper、绝不静默批量卸载）；支持类型筛选、排序、详情展开、卸载前后只读快照差异对比与归因校验（未归因项不进一键清理，遗留安装目录仅提供只读查看）。
- **只读命令行 `pcctl`**：输出 JSON，用于扫描、查看详情与生成方案，永不能批准或执行删除。

## 安装版与便携版区别

- **便携版（`*-portable.zip`）**：仅包含 `openPCManager.exe` 与 `pcctl.exe`，**不包含**提权组件 `OpenPCManager.Helper.exe`；当前用户功能可用，系统级设置保持只读。
- **安装版（`*-setup.exe`）**：安装到 `Program Files\openPCManager` 并附带 `OpenPCManager.Helper.exe`，在管理员独占写的 `%ProgramData%\openPCManager\*` 下保存系统级备份；按需支持全机启动项、系统级右键菜单、失效服务仅禁用、Defender PUA/云保护/网络保护与关闭远程桌面。
- 两者均提供**自带运行时**与**框架依赖（`fd`，需本机安装 .NET 11 Desktop Runtime）**两种包。下载后请对照 `SHA256SUMS.txt` 校验；首个公开版本尚未申请代码签名，Windows SmartScreen 可能会提示未知发布者。

## 环境

- Windows 11 24H2 或更高（`x64` / `ARM64`）
- .NET SDK 11.0.101（见 `global.json`）
- 可选：Inno Setup 6（`ISCC.exe`，用于编译安装程序 `.exe`）

## 构建、测试与发布

清理规则解析器来自子模块，克隆时请一并拉取：

```powershell
git clone --recurse-submodules https://github.com/web-casa/openPCManager.git
# 已经克隆过：git submodule update --init
```

```powershell
dotnet build openPCManager.slnx -c Release
dotnet test openPCManager.slnx -c Release --no-build
dotnet run --project src/OpenPCManager.App

# 发布双架构便携版 + 安装包暂存目录（检测到 ISCC.exe 会自动编译安装程序）
powershell -ExecutionPolicy Bypass -File tools/publish.ps1 -IncludeInstallerStage

# 发布完整 8 包发版矩阵并生成 artifacts/release/SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File tools/publish.ps1 -AppVersion 0.2.0 -IncludeInstallerStage -IncludeFrameworkDependent -PackageRelease
```

界面自动化冒烟测试（需要已登录桌面，使用临时设置与测试目录）：

```powershell
powershell -ExecutionPolicy Bypass -File tools/ui-smoke.ps1 -Exe artifacts/win-arm64/openPCManager.exe
```

## 命令行 `pcctl`

```powershell
pcctl scan
pcctl clean inspect --scan-id <扫描编号> --candidate-id <项目编号>
pcctl plan --scan-id <扫描编号> --free-gb 20
```

默认隐藏用户名和完整路径。输出格式见 [docs/schema/pcctl.schema.json](docs/schema/pcctl.schema.json)。

## 开发参数

`--shell Simple|Classic`、`--theme System|Light|Dark`、`--lang en|zh-Hans|zh-Hant|de|pseudo`、`--page <名称>`、`--size 960x620`、`--workarea 960x516`、`--scan-root <目录>`（必须位于 `%LocalAppData%\Temp` 下且含 `.openpcmanager-test-root` 标记文件）、`--settings <文件>`、`--open palette|confirm|result|scan|preview|spacescan|tray`、`--plan <计划文件>`、`--query <文字>`、`--step <向导步骤>`、`--screenshot <png>`。已安装版本会自动禁用开发/截图覆盖参数。

## 文档

- [交接说明](docs/handoff.md)
- [v0.2 规划与审查记录](docs/v0.2-plan.md)
- [v0.2 发布核查清单](docs/release-checklist-v0.2.md)
- [清理规则与审核记录](docs/rules.md)
- [开发方案](docs/development-plan.md)
- [测试策略](docs/testing.md)
- [第三方组件与许可证](THIRD-PARTY-NOTICES.md)

## 许可证

GPL-3.0-or-later，见 [LICENSE](LICENSE)。
