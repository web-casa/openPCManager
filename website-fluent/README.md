# 官网（Fluent 版）

与 `website/`（软陶版）并列的另一版官网，沿用 Windows 11 Fluent 的设计语言。纯静态，部署时只需要 `public/`；中文在 `/`，英文在 `/en/`。不请求任何第三方资源，字体全部用系统自带的。

```powershell
node website-fluent/build.mjs                 # 生成页面
$env:SITE_URL='https://你的域名'; node website-fluent/build.mjs   # 带上 canonical 和分享图链接
```

直接打开 `public/index.html` 即可预览。

## 数据来源

“这个能删吗”查询和十六样东西的内容不是手写的：

- `src/rules.json` 是 `pcctl mcp` 的 `list_clean_rules` 输出快照；规则变化后要重新导出。
- 名称、影响、清理原因和“不会影响”清单在构建时从 `src/OpenPCManager.App/Resources/Strings*.resx` 读取。
- 低风险规则标“可以清理”，其余标“需要你确认”（当前版本只预览、不执行）。

版本号、测试数量和下载文件名写在 `src/page.mjs` 与两份文案里，发版时要一起改。

## 素材

```powershell
node website-fluent/tools/generate.mjs --env <密钥文件> --out <图片目录>      # gpt-image-2.5，已有的跳过
python -I website-fluent/tools/cutout.py <图片目录>/fluent-desk.png <图片目录>/fluent-toys.png   # 抠掉洋红底
powershell -ExecutionPolicy Bypass -File website-fluent/tools/shots.ps1 -Exe <openPCManager.exe> -Out <截图目录>
python -I website-fluent/tools/images.py <图片目录> <截图目录>                 # 需要 Pillow、numpy 和 Windows 字体
```

界面截图是 2 倍大小（2560×1640）。发布版程序只能按 1 倍截图，要先在一个临时 worktree 里应用 `tools/screenshot-scale.patch` 再编译。首屏两侧的图标直接取自 `src/OpenPCManager.App/Assets/Icons`。

原图放在 `artifacts/website-fluent/`（不提交）。插画与底图由 AI 生成，界面截图是真实程序画面、虚构数据。

`heroes/` 是挑首屏时用的对比页，停在选定之前的样子（样式和脚本固定在 `heroes/snapshot/`），不再随正式页面更新，可以整个删掉。
