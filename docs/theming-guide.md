# OpenPCManager（开放电脑管家）主题风格开发指南

一套“主题风格”决定：配色（浅色与深色）、首屏主视觉、28 枚功能图标、圆角与边框、首屏文字颜色。主题不必和天气有关。

## 1. 内置主题

| `id` | 中文名 | 主视觉 | 图标 | 形状 |
| --- | --- | --- | --- | --- |
| `sky-blue` | 晴空蔚蓝（默认） | 6 张天气风景 `Assets/Sky/` | 标准 `Assets/Icons/` | 圆角 12 |
| `clay` | 软陶小屋 | 软陶书桌（与官网同款） | 软陶 3D | 大圆角、厚底边 |
| `flat` | 纯色极简 | 无图片，纯色 | 系统字形（Segoe Fluent Icons） | 小圆角 |
| `ink` | 水墨丹青 | 水墨山水 | 朱红印章 | 近直角、楷体标题 |
| `pixel` | 像素时光 | 16 位像素风景 | 像素图标 | 直角、粗边 |
| `neon` | 霓虹夜行 | 合成波天际线 | 霓虹灯牌 | 中圆角 |
| `aurora` | 极光玻璃 | 极光与磨砂玻璃 | 玻璃拟态 | 大圆角 |
| `botanical` | 植物手札 | 水彩植物 | 手札圆章 | 胶囊按钮 |
| `riso` | 孔版海报 | 三色版画灯塔 | 模切贴纸 | 直角按钮、粗黑边 |

代码位置：

- 模型与外部包加载：`src/OpenPCManager.Core/Theming/ThemeStyleModels.cs`
- 内置主题清单：`src/OpenPCManager.Core/Theming/ThemeStyleCatalog.cs`
- 运行时应用（画刷与形状资源）：`src/OpenPCManager.App/Palette.cs`
- 图标选择：`src/OpenPCManager.App/Art.cs`
- 主视觉：`src/OpenPCManager.App/Controls/SkyScene.cs`
- 名称与说明：四语 `.resx` 的 `ThemeStyle_<Key>_Name` / `_Desc`

## 2. 素材

```text
src/OpenPCManager.App/Assets/Themes/<theme-id>/
├── day.jpg              # 浅色模式主视觉
├── night.jpg            # 深色模式主视觉
└── icons/<name>.png     # 28 枚，160×160 透明底，文件名见 Art.cs
```

需要让画面随体检分数变化时，改放 `clear-day.jpg`、`fair-day.jpg`、`overcast-day.jpg` 和对应的 `-night.jpg`；程序优先找天气文件，没有再用 `day.jpg` / `night.jpg`。

主视觉要求：宽 `1600×600`，主体在右三分之一，左侧与顶部保持干净，颜色与该主题的 `SkyTint` 接近。首屏文字颜色是 `OnArt`：浅色画面用深色字，深色画面用白字。

重新生成（提示词在 `design/themes/prompts.json`，密钥文件里的 `hudim_key` 只发给图片接口）：

```powershell
node tools/generate-theme-art.mjs --env <密钥文件> --out <原图目录>     # 已有的图片会跳过，失败可直接重跑
python -I tools/pack-theme-art.py <原图目录>                           # 裁切图标、压缩主视觉（需要 Pillow）
```

## 3. 新增一套内置主题

1. 在 `ThemeStyleCatalog.cs` 里照现有条目添加：浅色、深色两组颜色，`ThemeArtworkSet`，`ThemeShape`。
2. 放入素材；四语 `.resx` 补名称与说明。
3. 跑测试。`ThemePackTests` 会检查素材齐全、图标完整、正文与按钮对比度不低于 4.5:1。

`ThemeShape.IconSet`：`null` 用标准图标，`"glyph"` 用系统字形，其他值是 `Assets/Themes/<值>/icons/`。

Windows 高对比度开启时，程序回到默认主题的图片、图标和形状，颜色全部取系统色。

## 4. 外部用户主题包（只改配色和主视觉）

放在 `%LocalAppData%\openPCManager\themes\<id>\`：`theme.json` 加同目录图片，无需重新编译。

- 目录名必须与 `manifest.id` 一致，且匹配 `^[a-z0-9][a-z0-9\-]{1,31}$`。
- `theme.json` 不超过 `256 KB`，单张图片不超过 `10 MB`，禁止符号链接和联接点。
- 颜色必须是 `#RRGGBB` 或 `#AARRGGBB`；最多加载 `24` 个包，非法或损坏的包会被跳过。
- `light` / `dark` 里可选 `onArt`、`navDisc`、`artButton`、`artButtonInk`；省略时按深色画面处理（白字）。
- 外部包不能带图标和形状，使用标准图标。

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

## 5. 预览

```powershell
dotnet build openPCManager.slnx -c Release
.\src\OpenPCManager.App\bin\Release\net11.0-windows\openPCManager.exe `
  --shell Classic --theme Light --style clay --lang zh-Hans `
  --page Home --size 1280x820 --screenshot artifacts\theme-clay-light.png
```

`--screenshot` 在屏幕外渲染。`--style` 只在开发版和便携版生效。
