// Builds the static site into website/public.
//   node website/build.mjs            render the pages and copy CSS/JS
//   node website/build.mjs --fonts    also re-download the font subsets (needed after copy changes)
// SITE_URL=https://example.org adds canonical/Open Graph links and sitemap.xml.
// RELEASED=1 removes the "first release is being prepared" note.
import { readFile, writeFile, mkdir, copyFile, rm } from 'node:fs/promises';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import page from './src/page.mjs';
import zh from './src/zh.mjs';
import en from './src/en.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const out = join(here, 'public');
const siteUrl = (process.env.SITE_URL ?? '').replace(/\/+$/, '');
const released = process.env.RELEASED === '1';

// Both languages must offer exactly the same strings.
const shape = (v, at = '') => (v && typeof v === 'object' ? Object.keys(v).sort().flatMap((k) => shape(v[k], `${at}.${k}`)) : [at]);
const [a, b] = [shape(zh), shape(en)];
const missing = [...a.filter((k) => !b.includes(k)), ...b.filter((k) => !a.includes(k))];
if (missing.length) throw new Error(`zh/en strings differ: ${missing.join(', ')}`);

await mkdir(join(out, 'en'), { recursive: true });
await mkdir(join(out, 'assets'), { recursive: true });
const pages = [
  [zh, join(out, 'index.html'), { root: './', path: '/' }],
  [en, join(out, 'en', 'index.html'), { root: '../', path: '/en/' }],
];
const html = [];
for (const [strings, file, where] of pages) {
  const result = page(strings, { ...where, released, siteUrl });
  html.push(result);
  await writeFile(file, result);
}
for (const name of ['site.css', 'site.js']) await copyFile(join(here, 'src', name), join(out, 'assets', name));

if (siteUrl) {
  await writeFile(join(out, 'sitemap.xml'), `<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n${['/', '/en/'].map((p) => `  <url><loc>${siteUrl}${p}</loc></url>`).join('\n')}\n</urlset>\n`);
  await writeFile(join(out, 'robots.txt'), `User-agent: *\nAllow: /\nSitemap: ${siteUrl}/sitemap.xml\n`);
}

if (process.argv.includes('--fonts')) await fonts();

// Self-hosted subsets holding only the characters the pages use (all three families are OFL).
async function fonts() {
  const ascii = Array.from({ length: 95 }, (_, i) => String.fromCharCode(32 + i)).join('');
  const used = [...new Set(ascii + html.join('') + '✓✕←→⇆↗…·“”—＋')].filter((c) => c >= ' ').sort();
  const families = [
    { name: 'Baloo 2', weights: [800], chars: used.filter((c) => c.codePointAt(0) < 0x2300) },
    { name: 'Nunito', weights: [400, 700], chars: used.filter((c) => c.codePointAt(0) < 0x2300) },
    { name: 'Noto Sans SC', weights: [400, 700, 900], chars: used },
  ];
  const dir = join(out, 'assets', 'fonts');
  await rm(dir, { recursive: true, force: true });
  await mkdir(dir, { recursive: true });
  const ua = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/140.0 Safari/537.36';
  const faces = [];
  for (const { name, weights, chars } of families) {
    for (const weight of weights) {
      const api = `https://fonts.googleapis.com/css2?family=${name.replaceAll(' ', '+')}:wght@${weight}&display=swap&text=${encodeURIComponent(chars.join(''))}`;
      const css = await get(api, ua).then((r) => r.text());
      const urls = [...css.matchAll(/url\((https:\/\/fonts\.gstatic\.com\/[^)]+)\)/g)].map((m) => m[1]);
      if (urls.length !== 1) throw new Error(`${name} ${weight}: expected one font file, got ${urls.length}`);
      const bytes = Buffer.from(await get(urls[0], ua).then((r) => r.arrayBuffer()));
      if (bytes.subarray(0, 4).toString() !== 'wOF2') throw new Error(`${name} ${weight}: not a WOFF2 file`);
      const file = `${name.toLowerCase().replaceAll(' ', '-')}-${weight}.woff2`;
      await writeFile(join(dir, file), bytes);
      faces.push(`@font-face{font-family:"${name}";font-style:normal;font-weight:${weight};font-display:swap;src:url(${file}) format("woff2")}`);
      console.log(`${file}: ${Math.round(bytes.length / 1024)} KB`);
    }
  }
  await writeFile(join(dir, 'fonts.css'), `${faces.join('\n')}\n`);
  await writeFile(join(dir, 'OFL.txt'), await readFile(join(here, 'tools', 'font-licenses.txt'), 'utf8'));
}

async function get(url, ua) {
  const response = await fetch(url, { headers: { 'User-Agent': ua }, signal: AbortSignal.timeout(60_000) });
  if (!response.ok) throw new Error(`HTTP ${response.status} for ${url.slice(0, 80)}`);
  return response;
}

console.log(`built ${pages.length} pages into ${out}${siteUrl ? ` for ${siteUrl}` : ''}`);
