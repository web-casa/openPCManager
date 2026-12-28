# OpenPCManager（开放电脑管家）主题风格与壁纸包开发指南

> 本文档面向 **Claude Code** 与主题作者，说明如何为已内置的主题风格框架补充高质量图片资源、调整配色或新增主题包。

## 1. 框架现状

核心契约已就绪：

- **模型与注册表**：[`src/OpenPCManager.Core/Theming/ThemeStyleModels.cs`](../src/OpenPCManager.Core/Theming/ThemeStyleModels.cs)
- **运行时调色板**：[`src/OpenPCManager.App/Palette.cs`](../src/OpenPCManager.App/Palette.cs)
- **动态天气背景控件**：[`src/OpenPCManager.App/Controls/SkyScene.cs`](../src/OpenPCManager.App/Controls/SkyScene.cs)
- **设置项持久化**：`AppSettings.ThemeStyle`（默认 `"sky-blue"`）与 `ConfigTransferService`（可选字段 `themeStyle`）
- **设置页可视化切换**：`SettingsView.xaml`「主题风格」色卡选择器（`Settings_ThemeStyle_{id}`）

内置 4 套主题：

| `id` | 中文名 | 英文名 | 内置资源目录 | 状态 |
| --- | --- | --- | --- | --- |
| `sky-blue` | 晴空蔚蓝 | Sky Blue | `src/OpenPCManager.App/Assets/Sky/` | 已有 6 张实图 |
| `emerald-forest` | 森屿青岚 | Emerald Forest | `src/OpenPCManager.App/Assets/Themes/emerald-forest/` | 渐变兜底（待补图） |
| `sunset-amber` | 暮光暖橘 | Sunset Amber | `src/OpenPCManager.App/Assets/Themes/sunset-amber/` | 渐变兜底（待补图） |
| `midnight-violet` | 星夜幻紫 | Midnight Violet | `src/OpenPCManager.App/Assets/Themes/midnight-violet/` | 渐变兜底（待补图） |

## 2. 为内置主题添加图片（零改代码自动生效）

只需向对应目录放入 6 张（或部分）统一构图的 JPG/PNG 图片，并确保 `.csproj` 已按通配符打包为 WPF `Resource`：

```text
src/OpenPCManager.App/Assets/Themes/<theme-id>/
├── clear-day.jpg       # 浅色模式 · 晴（高分）
├── fair-day.jpg        # 浅色模式 · 多云（中分）
├── overcast-day.jpg    # 浅色模式 · 阴（低分）
├── clear-night.jpg     # 深色模式 · 晴夜
├── fair-night.jpg      # 深色模式 · 多云夜
└── overcast-night.jpg  # 深色模式 · 阴夜
```

### 构图与对比度要求

- **尺寸建议**：`1920×720` 或 `1600×640`（横向宽幅，右侧为视觉焦点，左侧留出干净暗区供白色标题文字叠加）。
- **构图一致性**：同一套主题的 6 张图片应共享同一构图，保证评分天气切换时 cross-fade 自然。
- **对比度红线**：叠加 `Shade` / `Veil` 后，左侧白色主标题与顶部导航文字必须满足 **WCAG AA ≥ 4.5:1**。
- **高对比度模式**：Windows High Contrast 开启时，`Palette.Apply` 会强制回退至 `SystemColors`，禁止绕过。

## 3. 外部用户主题包格式（可选扩展）

无需重新编译，可在 `%LocalAppData%\openPCManager\themes\<id>\` 放置 `theme.json` + 同目录图片：

- 目录名必须与 `manifest.id` 完全一致，且匹配 `^[a-z0-9][a-z0-9\-]{1,31}$`。
- `theme.json` 不超过 `256 KB`，单张图片不超过 `10 MB`，禁止符号链接/联接点。
- 所有颜色值必须为 `#RRGGBB` 或 `#AARRGGBB`。
- 最多加载 `24` 个外部主题包，非法或损坏包会被安全跳过。

```json
{
  "id": "ocean-teal",
  "name": "深海碧澜",
  "description": "柔和海青色系主题。",
  "previewPrimaryHex": "#0E7490",
  "previewSecondaryHex": "#22D3EE",
  "previewSurfaceHex": "#F0F9FF",
  "fallbackLightStart": "#0C4A6E",
  "fallbackLightEnd": "#0284C7",
  "fallbackDarkStart": "#082F49",
  "fallbackDarkEnd": "#0E7490",
  "shadeOpacity": 0.72,
  "veilOpacity": 0.42,
  "light": {
    "ground": "#F0F9FF", "surface": "#FFFFFF", "raised": "#F5FBFF",
    "ink": "#0C2133", "inkSoft": "#47627A", "line": "#D6E8F5",
    "hover": "#0C0E7490", "selected": "#1A0E7490", "selectedLine": "#00000000",
    "brand": "#0E7490", "onBrand": "#FFFFFF", "brandInk": "#0A5A70", "brandSoft": "#E0F2FE",
    "good": "#1E9E34", "goodInk": "#12702A", "goodSoft": "#E1F4E5",
    "warn": "#C98600", "warnInk": "#8A5200", "warnSoft": "#FCF0DA",
    "danger": "#D13438", "dangerInk": "#B3262B", "dangerSoft": "#FCE7E7",
    "used": "#9CB8CC", "review": "#67C8DC", "clean": "#0E7490", "free": "#DCEBF5",
    "skyTint": "#083D56"
  },
  "dark": {
    "ground": "#081824", "surface": "#0E2435", "raised": "#133047",
    "ink": "#E6F4FA", "inkSoft": "#9BB9CC", "line": "#1D3E57",
    "hover": "#1422D3EE", "selected": "#2622D3EE", "selectedLine": "#00000000",
    "brand": "#22D3EE", "onBrand": "#06222B", "brandInk": "#7DE8F7", "brandSoft": "#10394A",
    "good": "#4CC38A", "goodInk": "#6FD6A3", "goodSoft": "#123429",
    "warn": "#F0B64A", "warnInk": "#F5C878", "warnSoft": "#3A2D14",
    "danger": "#FF8A8A", "dangerInk": "#FFA9A9", "dangerSoft": "#40201F",
    "used": "#48687D", "review": "#22859C", "clean": "#38D9F0", "free": "#163145",
    "skyTint": "#05141F"
  }
}
```

## 4. 开发与截图验证命令（Claude Code）

```powershell
# 编译
dotnet build OpenPCManager.slnx -c Release

# 离屏预览指定主题（浅色/深色 × 经典/简约）
.\src\OpenPCManager.App\bin\Release\net11.0-windows\openPCManager.exe `
  --shell Classic --theme Light --style emerald-forest --lang zh-Hans `
  --page Home --size 1280x820 --screenshot artifacts\theme-emerald-light.png

.\src\OpenPCManager.App\bin\Release\net11.0-windows\openPCManager.exe `
  --shell Classic --theme Dark --style midnight-violet --lang zh-Hans `
  --page Home --size 1280x820 --screenshot artifacts\theme-violet-dark.png
```

> 注：`--style` 仅在开发/便携版生效，在安装版与 MSIX 商店版中自动禁用。

## 5. 可继续扩展的方向（交给 Claude Code）

1. 生成/精修 `emerald-forest`、`sunset-amber`、`midnight-violet` 三套 6 张天气背景图放入 `src/OpenPCManager.App/Assets/Themes/<id>/`。
2. 增加更多精选主题（如「极简水墨」「樱花浅雾」「赛博青霓」「北欧松灰」）并同步四语 `.resx`（`ThemeStyle_<Key>_Name` / `_Desc`）。
3. 在「设置 → 主题风格」增加外部主题包导入按钮（走文件校验 + 大小限制 + 禁符号链接）与实时预览缩略图。
