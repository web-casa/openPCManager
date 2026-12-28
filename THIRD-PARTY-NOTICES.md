# 第三方组件与鸣谢

**OpenPCManager（开放电脑管家）** 是 [WebCasa（web.casa）](https://web.casa) 出品的开源项目，官网：[openpcmanager.com](https://openpcmanager.com)。

| 组件 | 版本 | 许可证 | 用途 |
|---|---|---|---|
| [WPF-UI](https://github.com/lepoco/wpfui) | 4.3.0 | MIT | 随应用分发 |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)（图标字体，由 WPF-UI 打包） | 随 WPF-UI 4.3.0 | MIT | 随应用分发 |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | 8.4.2 | MIT | 随应用分发 |
| [System.Management](https://github.com/dotnet/runtime) | 11.0.1 | MIT | 读取 Defender 状态（WMI），随应用分发 |
| [System.IO.Hashing](https://github.com/dotnet/runtime) | 11.0.1 | MIT | 重复文件 `XxHash3` 局部指纹，随应用分发 |
| [DnsClient](https://github.com/MichaCo/DnsClient.NET) | 1.8.0 | Apache-2.0 | v0.4 M1 网络诊断 DNS 解析（系统 DNS 与自定义对照 DNS），随应用分发 |
| [Hardware.Info](https://github.com/Jinjinov/Hardware.Info) | 110.0.0.1 | MIT | v0.4 M2 免驱动读取 CPU/内存/显卡/主板与 BIOS 基础硬件信息，随应用分发 |
| [ModelContextProtocol.Core](https://github.com/modelcontextprotocol/csharp-sdk) | 2.5.0 | Apache-2.0 | `pcctl mcp` 本地 stdio 只读 MCP 服务器，仅随 `pcctl` 分发 |
| [.NET 运行时](https://github.com/dotnet/runtime) 与 [WPF](https://github.com/dotnet/wpf) | 11.0 | MIT | 自带运行时版本分发 |
| [xunit.v3](https://github.com/xunit/xunit) | 4.0.4 | Apache-2.0 | 仅测试 |

## 引用的源码和数据

| 来源 | 版本 | 许可证 | 用了什么 |
|---|---|---|---|
| [FluentCleaner](https://github.com/builtbybel/FluentCleaner) | 提交 `b2220019fd681494ca05236287ffc86a050e2abd`（git 子模块 `third_party/FluentCleaner`） | MIT | `FluentCleaner.Core` 中读取 Winapp2 格式的 5 个源文件，未修改；它的清理代码不编译进本程序 |
| [Winapp2](https://github.com/MoscaDotTo/Winapp2) | 取自上述提交附带的 `Winapp2.ini`（文件头为 261208-custom） | [CC-BY-SA-4.0](https://creativecommons.org/licenses/by-sa/4.0/) | 57 个条目，部分只取其中几行；改动见 `src/OpenPCManager.Windows/Rules/winapp2-reviewed.ini` 文件头和[审核记录](docs/rules.md) |

`winapp2-reviewed.ini` 是 Winapp2 的改编内容，按 CC-BY-SA-4.0 分发，以资源形式嵌入 `openPCManager.Windows.dll`；原文可在上面的链接取得。

### v0.2 功能设计与交互借鉴（未直接复制源码）

以下项目仅在功能设计、数据结构与交互范式上提供参考，对应模块均为本项目独立编写（且未引用任何 PolyForm Shield 许可项目如 `Winhance` 的代码）：

| 项目 | 许可证 | 借鉴内容 |
|---|---|---|
| [WinDirStat](https://github.com/windirstat/windirstat) / [MangoDisk](https://github.com/chiyuki0325/MangoDisk) | GPL / GPL-3.0 | 只读空间地图（Treemap）与清理规则覆盖面 |
| [PopupBlocker](https://github.com/yinhang/PopupBlocker) | MIT | 用户态弹窗观察与进程级关闭策略 |
| [ContextMenuManager](https://github.com/BluePointLilac/ContextMenuManager) | GPL-3.0 | 5 类资源管理器右键菜单位置分类与 `LegacyDisable` 非破坏禁用 |
| [Harden Windows Security](https://github.com/HotCakeX/Harden-Windows-Security) | MIT | 面向家用电脑的精选加固项与可回滚思路 |
| [Bulk Crap Uninstaller](https://github.com/Klocman/Bulk-Crap-Uninstaller) / [RogueCleaner](https://github.com/AetiasHax/RogueCleaner) | Apache-2.0 / MIT | 卸载前后快照差异对比与只读孤儿目录审查 |
| [Czkawka](https://github.com/qarmin/czkawka) / [fclones](https://github.com/pkolaczk/fclones) | MIT / Apache-2.0 | v0.3 重复文件三级流水线（大小分组 → 硬链接去重 → 首尾指纹 → 流式 SHA-256） |
| [NETworkManager](https://github.com/BornToBeRoot/NETworkManager) / [System Informer](https://github.com/winsiderss/systeminformer) | GPL-3.0 / MIT | v0.4 M1 网络分层连通性排查思路与 `GetExtendedTcpTable`/`GetExtendedUdpTable` 进程-端口映射 |
| [CrystalDiskInfo](https://github.com/hiyohiyo/CrystalDiskInfo) | MIT | v0.4 M2 S.M.A.R.T. / NVMe 健康度与温度/磨损度指标设计参考（独立实现，零内核驱动） |

FluentCleaner 的许可证：

```text
MIT License

Copyright (c) 2026 A Belim app creation

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

MIT License

Copyright (c) 2021-present Leszek Pomianowski (WPF-UI)
Copyright (c) Microsoft Corporation (Fluent UI System Icons, .NET Runtime, WPF, System.Management, System.IO.Hashing)
Copyright (c) .NET Foundation and Contributors (CommunityToolkit.Mvvm)
Copyright (c) Jinjinov (Hardware.Info)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### Apache License 2.0（ModelContextProtocol.Core / DnsClient）

`pcctl` 引用官方 `ModelContextProtocol.Core`（2.5.0），`OpenPCManager.Windows` 引用 `DnsClient`（1.8.0），均遵循 [Apache License, Version 2.0](https://www.apache.org/licenses/LICENSE-2.0)，按原样使用，未修改其源码。

### Winapp2（CC-BY-SA-4.0）

`src/OpenPCManager.Windows/Rules/winapp2-reviewed.ini` 改编自 [MoscaDotTo/Winapp2](https://github.com/MoscaDotTo/Winapp2)（随 `FluentCleaner` 提交 `b222001` 附带的 `Winapp2.ini`，文件头为 `261208-custom`），保留逐项审核记录（见 `docs/rules.md`），并以 [Creative Commons Attribution-ShareAlike 4.0 International (CC-BY-SA-4.0)](https://creativecommons.org/licenses/by-sa/4.0/) 许可分发与嵌入。

## 图片素材

`Assets/Sky`、`Assets/Steps` 和 `Assets/Icons` 由 AI 为本项目生成；产品图标 `AppIcon.ico`（#03 方案）转换为 7 帧多分辨率图标。没有使用第三方图片。AI 生成内容的版权保护在各国规定不同，公开发布前再确认一次。
