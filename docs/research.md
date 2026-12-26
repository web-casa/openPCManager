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

**2026-12-26 复读源码（提交 `b222001`）。已定：按原方案引用。** 实际做法是子模块固定提交、只编译需要的 5 个源文件（解析器和数据类；安装检测后来去掉了），不引用它的工程，所以旧依赖和清理代码都不进来。下面是定之前的分析：

- 要用的部分很小：`Winapp2Parser.cs` 约 100 行，`DetectionService.cs` 约 110 行，`PathExpander.cs` 约 150 行，外加几个数据类。
- `PathExpander` 会展开任意环境变量，通配符可以从盘符根开始匹配，比本项目“只读已知目录下的子目录”宽。
- `FluentCleaner.Core` 目标是 netstandard2.0，带 System.Text.Json 8.0.5、IndexRange、Microsoft.Win32.Registry 依赖；没有发现单独发布的包，引用需要子模块或复制源码。
- `Winapp2.ini` 头部写明 4,126 条、CC-BY-SA-4.0。一条浏览器缓存规则常含十几个带通配符的 `FileKey`，本项目扫描器目前不支持通配目录和多模式。

| 做法 | 说明 |
|---|---|
| 自己写严格解析器（建议） | 不认识的键或变量直接停用整条规则，沿用现有扫描边界。代码量和“外层检查 + 引用”差不多，少一个外部依赖 |
| 复制解析器和数据类 | 保留 MIT 声明，仍要在外层做严格检查 |
| 子模块引用整个 Core | 跟进上游方便，但带入删除代码和旧依赖 |

无论哪种，工作量主要在扫描器支持通配目录、`ExcludeKey`，以及逐条审核规则。

## 安全能力参考（2026-12-26，读过部分源码，未运行）

### [Harden Windows Security](https://github.com/HotCakeX/Harden-Windows-Security)（MIT）

WinUI 3 应用，x64 和 ARM64，维护活跃（约 4,900 星）。加固项是 JSON 数据：两百多条，含注册表位置、目标值和微软文档链接。

- **可借鉴：** 数据化的规则格式；应用、验证、撤销三件套；逐条附官方依据。
- **不能照搬：** 它面向高安全场景，整套用在家用电脑上需要逐条挑选。撤销是删除该值或写回预设默认值（`RegistryManager/Manager.cs`），**不记录原值**；我们要先记录原值再改。
- **用法：** 不能当库引用，按条挑选规则数据，记入 `THIRD-PARTY-NOTICES.md`。

### [Scan-the-computer-for-viruses](https://github.com/yuchen0x1/Scan-the-computer-for-viruses)（MIT）

C#/.NET 10 WPF，2026-11 创建，2 星，发布版为 x64。查杀靠 Microsoft Defender，另有少量启发式脚本规则；“实时防护”是监视启动位置和轮询，只提示不拦截。

- **可借鉴：** 检查项清单；读不到的项目不计分、不默认显示安全；如实声明检测能力。
- **不要照搬：**
  - 禁用注册表启动项是在同一个 `Run` 键里给值改名（`WindowsStartupManager.cs`）。`Run` 键下的值无论叫什么都会执行，所以**读代码判断该禁用无效**（未实机验证）。
  - 启动文件夹项禁用后，界面上无法恢复。
  - 通过 `powershell -ExecutionPolicy Bypass -EncodedCommand` 调用系统接口，这种用法容易被安全软件当作可疑行为。我们直接用 WMI 和系统接口。

### 与 360 安全卫士、火绒的差距

| 能力 | 本项目的做法 | 能否做到 |
|---|---|---|
| 清理、启动项、卸载、残留、右键菜单、弹窗记录 | 自己实现 | 能 |
| 病毒扫描 | 调用 Defender | 能（依赖 Defender） |
| 流氓软件安装拦截 | 开启 Defender 的 PUA 防护 | 能（依赖 Defender） |
| 系统加固、安全体检 | 读取和设置 Windows 自带防护 | 能（改动需管理员） |
| 自研查杀引擎、行为拦截、自我保护 | — | **当前做不到** |

做不到的原因：事前拦截需要内核驱动，或 [Windows endpoint security platform](https://learn.microsoft.com/en-us/windows/win32/wesp/windows-endpoint-security-platform-portal)。后者首个版本只向 [Microsoft Virus Initiative](https://learn.microsoft.com/en-us/defender-xdr/virus-initiative-criteria) 成员开放，并要求 Azure Artifact Signing；加入该计划需要已发布的防护产品和独立实验室认证。

装有 360 或火绒时，Defender 通常会让出实时防护，相关功能要先识别当前由谁防护。

[PUA 防护](https://learn.microsoft.com/en-us/defender-endpoint/detect-block-potentially-unwanted-apps-microsoft-defender-antivirus)在未接入企业管理的电脑上默认是审核模式：只记录，不拦截。本机实测为审核模式，网络保护、受控文件夹访问和 ASR 规则均未开启，篡改防护开启。篡改防护是否影响程序修改这些设置，尚未验证。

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
| [Fluent Emoji](https://github.com/microsoft/fluentui-emoji) | MIT | 1B 用过 15 张 3D PNG，视觉优化后换成自有图标 |

### 液态玻璃

找到的 WinUI 3 方案（如 [LiquidGlassWinUI3](https://github.com/JamesLinYJ/LiquidGlassWinUI3)、[WinUI.Composition.Hlsl](https://github.com/Millennium-Science-Technology-R-D-Inst/WinUI.Composition.Hlsl)）不能在 WPF 中使用。WPF 侧有第三方着色器实现（如 [liquid-glass-mac-windows-ios-android](https://github.com/rookasrudzianskas/liquid-glass-mac-windows-ios-android)、[correct-liquid-glass](https://github.com/Shram1404/correct-liquid-glass)），成熟度未验证，且要自行提供背景画面。

**结论：** 只做磨砂玻璃（背景模糊 + 半透明 + 高光描边），不做折射，不加依赖。微软自己的材质是 Mica 和 Acrylic，Mica 可作为后续改进。
