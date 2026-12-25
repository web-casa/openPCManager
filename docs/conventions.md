# 开发规范

## 工程与代码

- C# 15 / .NET 11，开启可空引用类型，**警告视为错误**。
- NuGet 版本集中在 `Directory.Packages.props`，锁文件提交到仓库。新增依赖要先核对许可证与 GPL-3.0 兼容。
- `Core` 不引用 WPF，不直接调用 Windows API。
- 两套界面共用 ViewModel；任何改动类操作都经 `ApprovalGate`，不另开确认路径。开发参数只能预览结果，不能调用批准。
- 换行统一 LF。含中文的 `.ps1` 保存为带 BOM 的 UTF-8（Windows PowerShell 5.1 需要）。

## 界面

- 文字全部走资源文件（`{l:T Key}`），代码和 XAML 里不写死。新增文案同时补齐已支持的语言。
- 同一功能在同一套界面里只用一个名称。经典界面用直白说法。
- 布局要能放下长文本：用 `--lang pseudo --size 960x620` 检查。
- 窄窗口也要检查：简约界面最窄 720（导航收成图标），经典界面最窄 900。
- 深色和浅色都要检查。颜色只在 `Palette.cs` 里定义，XAML 用 `{DynamicResource …Brush}`。新增颜色组合时在 `DesignTests` 里补对比度检查（文字 4.5:1，图形 3:1）。
- 字号用 `Styles.xaml` 里的样式：Display 64、Title 30、Section、正文、Secondary、Caption。大字号用细体，一页只有一个最大的字。
- 列表放在圆角 12 的 `Card` 里，每行用 `Line`；图标和勾选框的左边缘对齐卡片内边距。
- 天空画面上的白字：左侧文字用 `SkyScene.Shade`，顶部整行导航用 `Veil`，保证可读。
- 文案不吓人：没有“雷暴”这类天气，不用“严重”“危险”催促用户。
- 可点击控件要能用键盘操作，并设置稳定的 `AutomationId`。
- 确认框默认焦点放在“取消”。

### 动效与视觉效果

- 时长只用 167 / 250 毫秒（天空变化、太阳升起和数字递增例外，1100 毫秒），进场缓动 `cubic-bezier(0,0,0,1)`。
- 元素的基础值始终是最终状态，动画结束后不依赖动画保持值。关掉动效不影响任何功能。
- Windows 关闭“动画效果”时不播放；关闭“透明效果”或开启高对比度时不模糊；设置里另有总开关。
- 天空随指针轻微移动，停下后不再占用处理器。
- 两种图标：导航、按钮和状态用 Fluent System Icons（`ui:SymbolIcon`）；大图标用自有的一套（`Art.cs`、`Assets/Icons`），只作装饰，不单独传达信息。
- 自有图标的风格：Fluent 的圆润造型和柔和渐变，只用蓝色系，每个图标一处暖橙色。新增图标沿用 `design/art/prompts.json` 里的 `iconStyle`。

### 图片素材

1. 在 `design/art/prompts.json` 写提示词，用 `tools/generate-art.mjs` 生成到新的临时目录。密钥只从本地文件读取，不写进仓库、不打印。
2. 人工看过再用 `tools/pack-art.ps1`（风景、步骤图）或 `tools/pack-icons.ps1`（图标）打包进 `Assets`。应用图标由 `tools/make-icon.ps1` 绘制。
3. 同一地点的不同天气和昼夜都从 `fair-day` 改图得到，构图必须对齐。

## 安全

见 [开发方案](development-plan.md) 第 5 节。开发过程中另外遵守：

- 测试只使用自动创建的目录，绝不拿真实用户目录当样本。
- 注册表、服务、计划任务的写操作只在虚拟机或 Windows 沙盒测试。
- 未经同意不创建远程仓库、不推送、不发布、不申请证书。

## 测试

| 手段 | 命令 | 说明 |
|---|---|---|
| 单元测试 | `dotnet test --solution openPCManager.slnx` | Microsoft.Testing.Platform |
| 点击和按键测试 | `tools/ui-smoke.ps1 -Exe <exe> [-Stress]` | 使用临时设置；按键只在本程序位于前台时发送；跳过时结果为 `PARTIAL` |
| 内置截图 | `--screenshot <png>` | 快，但**画不出模糊和阴影** |
| 系统窗口截图 | `tools/capture-window.ps1` | 检查玻璃效果时用 |
| 成批截图 | `tools/capture-sheet.ps1 -Exe <exe> -Out <dir> -Shots "名称\|参数",…` | 几个窗口同时启动，拼成总览图 |

分层和各阶段要求见[测试策略](testing.md)。报告结果时说明哪些检查没有做。

## 版本与提交

- 提交者：WebCasa &lt;contact@web.casa&gt;。
- 提交说明用英文，阶段性提交以阶段编号开头（如 `1B: …`）。
- 阶段完成标准见开发方案第 7 节，**未经确认不进入下一阶段**。

## 第三方内容

移植源码或引入素材时，在 `THIRD-PARTY-NOTICES.md` 记录来源、版本和许可证。`LICENSE` 与声明文件随构建和发布输出。
