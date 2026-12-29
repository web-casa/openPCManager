// Builds the static site into website-fluent/public.
//   node website-fluent/build.mjs
// SITE_URL=https://example.org adds canonical and Open Graph links.
import { writeFile, mkdir, copyFile } from 'node:fs/promises';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import page from './src/page.mjs';
import { load } from './src/data.mjs';
import zh from './src/zh.mjs';
import en from './src/en.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const out = join(here, 'public');
const siteUrl = (process.env.SITE_URL ?? '').replace(/\/+$/, '');

const shape = (v, at = '') => (v && typeof v === 'object' ? Object.keys(v).sort().flatMap((k) => shape(v[k], `${at}.${k}`)) : [at]);
const [a, b] = [shape(zh), shape(en)];
const missing = [...a.filter((k) => !b.includes(k)), ...b.filter((k) => !a.includes(k))];
if (missing.length) throw new Error(`zh/en strings differ: ${missing.join(', ')}`);

await mkdir(join(out, 'en'), { recursive: true });
await mkdir(join(out, 'assets'), { recursive: true });
for (const [strings, file, where] of [[zh, join(out, 'index.html'), { root: './', path: '/' }], [en, join(out, 'en', 'index.html'), { root: '../', path: '/en/' }]]) {
  await writeFile(file, page(strings, await load(strings.key), { ...where, siteUrl }));
}
for (const name of ['site.css', 'site.js']) await copyFile(join(here, 'src', name), join(out, 'assets', name));
console.log(`built 2 pages into ${out}`);
