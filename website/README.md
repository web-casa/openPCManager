# 官网

开放电脑管家 / OpenPCManager 的官方网站，设计方向为“软陶小屋”（六个备选设计稿在 `design/website/`）。
纯静态页面，部署时只需要 `public/` 目录。中文在 `/`，英文在 `/en/`。

## 修改与构建

| 想改什么 | 改哪里 |
|---|---|
| 文案 | `src/zh.mjs`、`src/en.mjs`（键必须一一对应，否则构建失败） |
| 结构 | `src/page.mjs` |
| 样式、交互 | `src/site.css`、`src/site.js` |

```powershell
node website/build.mjs            # 生成页面
node website/build.mjs --fonts    # 改过文案后：重新裁剪字体子集（需要联网访问 Google Fonts）
```

`public/` 里的 HTML、CSS、JS 由构建生成，不要直接改。字体按页面实际用到的字裁剪，新增汉字后忘了加 `--fonts`，这些字会回退到系统字体。

本地预览：在 `public/` 目录起任意静态服务器，或直接打开 `public/index.html`。

## 发布前要定的事

| 环境变量 | 作用 |
|---|---|
| `SITE_URL=https://你的域名` | 生成 canonical、分享预览图链接、`sitemap.xml`、`robots.txt` |
| `RELEASED=1` | 去掉“首个公开版本还在准备中”的提示 |

- 下载按钮目前指向 GitHub Releases 页面；仓库还没有发布任何版本。
- 代码签名、发布版本号变化后，复查下载区和常见问题里的说明。
- 部署本身（GitHub Pages 或其他）尚未配置。

## 素材

```powershell
# 1. 软陶插画（gpt-image-2.5，密钥文件里的 hudim_key；已存在的图片会跳过）
node website/tools/generate.mjs --env <密钥文件> --out <插画目录>
# 2. 程序截图（离屏渲染，只用临时虚构数据）
powershell -ExecutionPolicy Bypass -File website/tools/shots.ps1 -Exe <openPCManager.exe> -Out <截图目录>
# 3. 压缩成网页素材，含图标和分享预览图（需要 Pillow 和 Windows 自带的微软雅黑）
python -I website/tools/images.py <插画目录> <截图目录>
```

本机生成时的原图放在 `artifacts/website-art/`（不提交）。

## 文案原则

与程序一致：不虚构提速数字和下载量，不编造评价，不吓人；能撤销和不能撤销的分开说清楚；
不使用第三方产品的名称和素材，页脚保留与 Microsoft 无关联的声明。
