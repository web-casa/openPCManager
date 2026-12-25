# openPCManager

开源的 Windows 11 电脑管家，提供简约和经典两套界面。目前在**阶段 2**：“安全驾驶舱”页读取本机的实际防护状态和资源占用（只读）；其他页面仍是示例数据。程序不更改电脑设置，也不删除文件。

## 环境

- Windows 11 24H2 或更高
- .NET SDK 11.0.101（见 `global.json`）

## 构建与运行

```powershell
dotnet build openPCManager.slnx
dotnet test --solution openPCManager.slnx
dotnet run --project src/OpenPCManager.App

# 发布自带运行时的版本（win-x64 或 win-arm64）
dotnet publish src/OpenPCManager.App -c Release -r win-arm64 --self-contained -o artifacts/win-arm64
```

界面点击测试（需要已登录的桌面，使用临时设置文件）：

```powershell
powershell -ExecutionPolicy Bypass -File tools/ui-smoke.ps1 -Exe artifacts/win-arm64/openPCManager.exe
```

加 `-Stress` 会把界面来回切换 50 次并记录内存和句柄。

## 开发参数

`--shell Simple|Classic`（页面名称如 `security`、`cleanup`）、`--theme System|Light|Dark`、`--lang en|zh-Hans|pseudo`、`--page <名称>`、`--size 960x620`、`--settings <文件>`、`--open palette|confirm|result`、`--query <文字>`、`--step <向导步骤>`、`--screenshot <png>`（渲染后退出，不保存设置；画不出模糊和阴影）。`pseudo` 会把文字加长约 40%，用来检查德语这类长文本。

用户设置保存在 `%LocalAppData%\openPCManager\settings.json`。

## 文档

- [背景与需求决策](docs/background.md)
- [调研记录](docs/research.md)
- [技术栈](docs/tech-stack.md)
- [开发方案](docs/development-plan.md)
- [开发规范](docs/conventions.md)
- [测试策略](docs/testing.md)
- [进度与验收记录](docs/progress.md)
- [界面稿](design/ui-concepts.html)
- [第三方组件](THIRD-PARTY-NOTICES.md)

## 许可证

GPL-3.0-or-later，见 [LICENSE](LICENSE)。
