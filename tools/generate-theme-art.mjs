// Generates the theme banners and icon sheets described in design/themes/prompts.json.
//   node tools/generate-theme-art.mjs --env <file with hudim_key=...> --out <dir> [--only clay,ink]
// The key is only ever sent to the API host below and is never printed.
// Pictures already in --out are skipped, so a failed run can simply be repeated.
import { readFile, writeFile, mkdir, access } from 'node:fs/promises';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const API = 'https://api.hud.im/v1/images/';
const args = {};
for (let i = 2; i < process.argv.length; i += 2) args[process.argv[i].replace(/^--/, '')] = process.argv[i + 1];
if (!args.env || !args.out) throw new Error('--env and --out are required');

const key = (await readFile(args.env, 'utf8')).match(/^\s*hudim_key\s*=\s*["']?([^"'\r\n]+)/m)?.[1].trim();
if (!key) throw new Error('hudim_key not found');

const spec = JSON.parse(await readFile(join(dirname(fileURLToPath(import.meta.url)), '../design/themes/prompts.json'), 'utf8'));
await mkdir(args.out, { recursive: true });
const exists = (p) => access(p).then(() => true, () => false);

async function request({ prompt, size, from, transparent }, attempt) {
  // The gateway sometimes answers with chat text instead of a picture; saying so up front helps.
  const direct = `Generate the image described below right now. Output the picture itself, not a text reply.\n\n${prompt}`;
  // Retries rotate through the model family, which reaches different upstream accounts.
  const family = [spec.model, `${spec.model}-flare`, `${spec.model}-sunburst`];
  const common = { model: family[(attempt - 1) % family.length], size, prompt: direct, quality: 'high', ...(transparent && { background: 'transparent' }) };
  const signal = AbortSignal.timeout(9 * 60_000);
  let response;
  if (from) {
    const form = new FormData();
    for (const [k, v] of Object.entries(common)) form.set(k, v);
    form.set('image', new Blob([await readFile(join(args.out, `${from}.png`))], { type: 'image/png' }), 'source.png');
    response = await fetch(API + 'edits', { method: 'POST', headers: { Authorization: `Bearer ${key}` }, body: form, signal });
  } else {
    response = await fetch(API + 'generations', {
      method: 'POST',
      headers: { Authorization: `Bearer ${key}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ ...common, n: 1 }),
      signal,
    });
  }
  const text = await response.text();
  if (!response.ok) throw new Error(`HTTP ${response.status} ${text.slice(0, 200)}`);
  const data = JSON.parse(text).data[0];
  const bytes = data.b64_json ? Buffer.from(data.b64_json, 'base64') : Buffer.from(await (await fetch(data.url)).arrayBuffer());
  if (bytes.length < 24 || bytes.readUInt32BE(0) !== 0x89504e47) throw new Error('not a PNG');
  return bytes;
}

let running = 0;
const waiting = [];
async function slot(job) {
  if (running >= 2) await new Promise((r) => waiting.push(r));
  else running++;
  try { return await job(); } finally { const next = waiting.shift(); if (next) next(); else running--; }
}

async function draw(name, item, fallback) {
  const target = join(args.out, `${name}.png`);
  if (await exists(target)) return console.log(`${name}: kept`);
  for (let attempt = 1; ; attempt++) {
    const started = Date.now();
    try {
      // Edits fail more often than fresh generations, so later attempts alternate with a full description.
      const use = fallback && attempt > 2 && attempt % 2 === 1 ? fallback : item;
      const bytes = await slot(() => request(use, attempt));
      await writeFile(target, bytes);
      return console.log(`${name}: ${bytes.readUInt32BE(16)}x${bytes.readUInt32BE(20)}, ${Math.round((Date.now() - started) / 1000)} s`);
    } catch (e) {
      console.error(`${name} attempt ${attempt}: ${String(e.message ?? e).slice(0, 120)}`);
      if (attempt === 16) throw e;
      await new Promise((r) => setTimeout(r, Math.min(90_000, 15_000 * attempt)));
    }
  }
}

// Banners and the first sheet are drawn fresh; the night banner and second sheet are edits of them,
// each with a self-contained description to fall back on when editing keeps failing.
async function theme(id) {
  const t = spec.themes[id];
  if (!t) throw new Error(`unknown theme ${id}`);
  const night = t.night.replace(/^Keep this exact composition( and objects)?\. /, '');
  const sheetB = spec.sheetB.replace(/^Using exactly the same icon style, palette, weight and lighting as this sheet, draw a new sheet of/, 'A sheet of');
  await Promise.all([
    draw(`${id}-day`, { prompt: `${t.day}\n\n${spec.heroRule}`, size: spec.heroSize })
      .then(() => draw(
        `${id}-night`,
        { prompt: `${t.night}\n\n${spec.heroRule}`, size: spec.heroSize, from: `${id}-day` },
        { prompt: `${t.day}\n\nPaint this same scene at night instead. ${night}\n\n${spec.heroRule}`, size: spec.heroSize },
      )),
    draw(`${id}-icons-a`, { prompt: `${spec.sheetA}\n\n${t.icons}`, size: '2048x2048', transparent: true })
      .then(() => draw(
        `${id}-icons-b`,
        { prompt: `${spec.sheetB}\n\n${t.icons}`, size: '2048x1536', transparent: true, from: `${id}-icons-a` },
        { prompt: `${sheetB}\n\n${t.icons}`, size: '2048x1536', transparent: true },
      )),
  ]);
}

const ids = args.only ? args.only.split(',') : Object.keys(spec.themes);
const results = await Promise.allSettled(ids.map(theme));
const failed = ids.filter((_, i) => results[i].status === 'rejected');
if (failed.length) { console.error(`failed: ${failed.join(',')}`); process.exitCode = 1; }
