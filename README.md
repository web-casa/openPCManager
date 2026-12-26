# openPCManager

开源的 Windows 11 电脑管家，提供简约和经典两套界面。目前在**阶段 2**：“安全”页读取本机的实际防护状态和资源占用，清理页和方案对比页显示真实扫描结果（临时文件、浏览器缓存、常用软件和开发工具的缓存与日志，共 27 条[规则](docs/rules.md)），只能预览；其他页面仍是示例数据。程序不更改电脑设置，也不删除文件。

## 环境

- Windows 11 24H2 或更高
- .NET SDK 11.0.101（见 `global.json`）

## 构建与运行

清理规则的解析器来自子模块，克隆时一起取回：

```powershell
git clone --recurse-submodules https://github.com/web-casa/openPCManager.git
# 已经克隆过：git submodule update --init
```

```powershell
dotnet build openPCManager.slnx
dotnet test --solution openPCManager.slnx
dotnet run --project src/OpenPCManager.App

# 发布自带运行时的版本：程序和 pcctl 放在 artifacts/<架构>/
powershell -ExecutionPolicy Bypass -File tools/publish.ps1
```

界面点击测试（需要已登录的桌面，使用临时设置文件）：

```powershell
powershell -ExecutionPolicy Bypass -File tools/ui-smoke.ps1 -Exe artifacts/win-arm64/openPCManager.exe
```

加 `-Stress` 会把界面来回切换 50 次并记录内存和句柄。

## 命令行 pcctl

只读：查看扫描结果、按目标生成方案，输出 JSON，不能清理。

```powershell
pcctl scan
pcctl clean inspect --scan-id <扫描编号> --candidate-id <项目编号>
pcctl plan --scan-id <扫描编号> --free-gb 20
```

要在界面里查看某个方案，把 `pcctl plan` 的输出存成文件，在方案对比页点“打开 pcctl 计划文件”。界面按本机快照重新核对，只能预览。

默认不显示用户名和完整路径。扫描快照保存在 `%LocalAppData%\openPCManager\scans`，保留 7 天。输出格式见 [docs/schema](docs/schema/pcctl.schema.json)。

## 开发参数

`--shell Simple|Classic`（页面名称如 `security`、`cleanup`）、`--theme System|Light|Dark`、`--lang en|zh-Hans|pseudo`、`--page <名称>`、`--size 960x620`、`--workarea 960x516`（模拟小屏幕）、`--scan-root <目录>`（测试模式：必须位于 `%LocalAppData%\Temp` 下且包含 `.openpcmanager-test-root` 标记文件，否则报错并以退出码 `2` 拒绝启动；不会回退到真实用户目录）、`--settings <文件>`、`--open palette|confirm|result|scan|preview`、`--plan <计划文件>`、`--query <文字>`、`--step <向导步骤>`、`--screenshot <png>`（渲染后退出，不保存设置；画不出模糊和阴影）。`pseudo` 会把文字加长约 40%，用来检查德语这类长文本。

用户设置保存在 `%LocalAppData%\openPCManager\settings.json`。

## 文档

- [交接说明](docs/handoff.md)：接手开发从这里开始
- [下一步开发计划](docs/next-steps.md)
- [背景与需求决策](docs/background.md)
- [调研记录](docs/research.md)
- [技术栈](docs/tech-stack.md)
- [开发方案](docs/development-plan.md)
- [开发规范](docs/conventions.md)
- [清理规则与审核记录](docs/rules.md)
- [测试策略](docs/testing.md)
- [进度与验收记录](docs/progress.md)
- [界面稿](design/ui-concepts.html)
- [第三方组件](THIRD-PARTY-NOTICES.md)

## 许可证

GPL-3.0-or-later，见 [LICENSE](LICENSE)。
