// Builds the review pages: the current site with each alternative first screen swapped in.
//   node website-fluent/heroes/build.mjs     (run website-fluent/build.mjs first for the assets)
import { writeFile } from 'node:fs/promises';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import page from '../src/page.mjs';
import { load } from '../src/data.mjs';
import zh from '../src/zh.mjs';
import { VARIANTS } from './variants.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const data = await load('zh');
const base = page(zh, data, { root: '../public/', path: '/', siteUrl: '' }).replace('href="en/"', 'href="../public/en/"');
const start = base.indexOf('<section class="hero" id="top">');
const end = base.indexOf('<section class="shell block" id="can">');
if (start < 0 || end < 0) throw new Error('hero markers not found');

const names = ['当前版', ...VARIANTS.map((v) => v[0])];
const picker = (here_) => `<nav class="picker" aria-label="切换首屏版本"><a href="index.html" title="全部版本">▦</a>${names.map((name, i) => `<a href="${i}.html"${i === here_ ? ' aria-current="page"' : ''}><b>${i}</b><span>${name}</span></a>`).join('')}</nav>`;
const wrap = (html, i) => html
  .replace('</head>', '<link rel="stylesheet" href="heroes.css">\n</head>')
  .replace('</body>', `<script>if(new URLSearchParams(location.search).has('clean'))document.documentElement.classList.add('clean')</script><style>.clean .picker{display:none}</style>${picker(i)}<script src="heroes.js" defer></script>\n</body>`);

await writeFile(join(here, '0.html'), wrap(base, 0));
for (const [i, [name, , render]] of VARIANTS.entries()) {
  const html = base.slice(0, start) + render(data) + '\n\n' + base.slice(end);
  await writeFile(join(here, `${i + 1}.html`), wrap(html.replace('<title>', `<title>首屏 ${i + 1} ${name} · `), i + 1));
}

const cards = [['当前版', '输入查询 + 电路板走线。'], ...VARIANTS.map(([name, text]) => [name, text])];
await writeFile(join(here, 'index.html'), `<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>首屏版本对比</title>
<style>*{box-sizing:border-box;margin:0;padding:0}body{background:#f3f3f3;color:#1a1a1a;font:15px/1.65 "Segoe UI","Microsoft YaHei",sans-serif;padding:clamp(20px,4vw,56px)}
@media(prefers-color-scheme:dark){body{background:#202020;color:#eee}}
h1{max-width:1200px;margin:0 auto 28px;font-size:clamp(28px,4vw,44px)}main{max-width:1200px;margin:0 auto;display:grid;grid-template-columns:repeat(auto-fill,minmax(min(100%,520px),1fr));gap:28px}
a{color:inherit;text-decoration:none}img{display:block;width:100%;aspect-ratio:16/10;object-fit:cover;object-position:top;border-radius:10px;border:1px solid rgba(128,128,128,.25);transition:transform .4s,box-shadow .4s}
a:hover img{transform:translateY(-4px);box-shadow:0 16px 40px rgba(0,0,0,.18)}h2{font-size:19px;margin-top:12px}p{opacity:.72}</style></head>
<body><h1>首屏的几个版本</h1><main>${cards.map(([name, text], i) => `<a href="${i}.html"><img src="previews/${i}.jpg" alt="版本 ${i} ${name}"><h2>${i} ${name}</h2><p>${text}</p></a>`).join('')}</main></body></html>
`);
console.log(`built ${VARIANTS.length + 1} hero pages`);
