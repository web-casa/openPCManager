# 调研记录

调研日期：2026-12-26。**除注明“读过源码”的项目外，只看过 README 或搜索摘要。** 许可证和活跃度以各仓库当前内容为准，移植任何代码前必须重新核对。

## 同类与可复用项目

| 项目 | 许可证 | 对本项目的价值 |
|---|---|---|
| [FluentCleaner](https://github.com/builtbybel/FluentCleaner) | MIT | 规则解析、软件检测、路径展开可引用（读过部分源码） |
| [Winapp2](https://github.com/MoscaDotTo/Winapp2) | CC-BY-SA-4.0 | 清理规则数据，需独立存放并署名 |
| [Bulk Crap Uninstaller](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller) | Apache-2.0 | 软件识别和残留判断 |
| [MangoDisk](https://github.com/harry0703/MangoDisk) | GPL-3.0 | 功能最接近的竞品之一（Rust/Tauri） |
| [3z9wOpt](https://github.com/3z9w/3z9wopt) | GPL-3.0 | 功能接近的竞品 |
| [roomy](https://github.com/krezio/roomy) | MIT | C#/WPF 清理工具，可参考扫描与安全防护 |
| [RogueCleaner](https://github.com/aakk007/RogueCleaner) | MIT | 厂商识别与残留检测 |
| [RID Uninstaller](https://github.com/Buggo404/RID-Uninstaller) | MIT | 卸载 |
| [cleanzo](https://github.com/echoVic/cleanzo) | MIT | 清理 |
| [Mole](https://github.com/tw93/Mole)、[WinMole](https://github.com/bhadraagada/winmole) | GPL-3.0 | 清理规则和命令行交互 |
| [PopupBlocker](https://github.com/WayneZhang762/PopupBlocker) | MIT | 弹窗识别思路（任务栏按钮特征），v0.2 用 |
| [WinMemoryCleaner](https://github.com/IgorMundstein/WinMemoryCleaner) | GPL-3.0 | 只作对照，本项目不做强制释放内存 |
| [System Informer](https://github.com/winsiderss/systeminformer) | MIT | 进程与服务信息 |
| [WinDirStat](https://github.com/windirstat/windirstat) | GPL（版本待核对） | 磁盘空间地图，v0.2 参考 |
| [ContextMenuManager](https://github.com/BluePointLilac/ContextMenuManager) | GPL-3.0 | 右键菜单管理 |
| [Winhance](https://github.com/memstechtips/Winhance) | PolyForm Shield | **不可复制代码** |

### FluentCleaner 的使用边界

只用解析、检测和路径展开。不用它的默认勾选、`AnalyzeAsync` 和 `CleanAsync`。它的解析器忽略不认识的字段，需要在外层检查并停用整条规则。

## 技术选型

- **.NET 11：** 与 .NET 10 终止支持日期相同（2028-11-14）。注意 .NET 11 对 x64 处理器的最低指令集要求提高到 x86-64-v2。
- **WPF 而非 WinUI 3：** 打包和部署简单，便携版容易做，托盘和系统接口资料多。代价是系统新材质和新控件要靠 WPF-UI 或自行实现。

## 界面与动效（1B）

### 微软规范

- [Windows 动效](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion)与[时长和缓动](https://learn.microsoft.com/en-us/windows/apps/design/motion/timing-and-easing)：标准时长 83 / 167 / 250 毫秒；进场用 `cubic-bezier(0,0,0,1)`，离场用 `(1,0,1,1)`。
- [Fluent 2 动效](https://fluent2.microsoft.design/motion)。
- [microsoft/win-dev-skills](https://github.com/microsoft/win-dev-skills) 提供 WinUI 设计类 agent skill，现转到 [winappCli](https://github.com/microsoft/winappCli) 维护。**本次没能取到技能正文（404/503），没有安装任何第三方 skill。**

### 图标与表情

| 素材 | 许可证 | 结论 |
|---|---|---|
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) | MIT | 采用，WPF-UI 已内置 |
| [Fluent Emoji](https://github.com/microsoft/fluentui-emoji) | MIT | 只取 14 张 3D PNG |

### 液态玻璃

找到的 WinUI 3 方案（如 [LiquidGlassWinUI3](https://github.com/JamesLinYJ/LiquidGlassWinUI3)、[WinUI.Composition.Hlsl](https://github.com/Millennium-Science-Technology-R-D-Inst/WinUI.Composition.Hlsl)）不能在 WPF 中使用。WPF 侧有第三方着色器实现（如 [liquid-glass-mac-windows-ios-android](https://github.com/rookasrudzianskas/liquid-glass-mac-windows-ios-android)、[correct-liquid-glass](https://github.com/Shram1404/correct-liquid-glass)），成熟度未验证，且要自行提供背景画面。

**结论：** 只做磨砂玻璃（背景模糊 + 半透明 + 高光描边），不做折射，不加依赖。微软自己的材质是 Mica 和 Acrylic，Mica 可作为后续改进。
