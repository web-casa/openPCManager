// Generates the app's illustrations with an OpenAI-compatible image API.
//   node tools/generate-art.mjs --env <file> --out <new dir> --only fair-day,wizard-check [--ref <dir>]
// The key is read from <file> (hudim_key=...) and is only ever sent to the API host below.
// Prompts live in design/art/prompts.json. Entries with "from" edit an earlier picture, so
// the same landscape can change weather and time of day. Requests run at the same time.
import { readFile, writeFile, mkdir } from 'node:fs/promises';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const API = 'https://api.hud.im/v1/images/';
const args = {};
for (let i = 2; i < process.argv.length; i += 2) args[process.argv[i].replace(/^--/, '')] = process.argv[i + 1];
if (!args.env || !args.out || !args.only) throw new Error('--env, --out and --only are required');

const key = (await readFile(args.env, 'utf8')).match(/^\s*hudim_key\s*=\s*["']?([^"'\r\n]+)/m)?.[1].trim();
if (!key) throw new Error('hudim_key not found');

const spec = JSON.parse(await readFile(join(dirname(fileURLToPath(import.meta.url)), '../design/art/prompts.json'), 'utf8'));
await mkdir(args.out, { recursive: true });

async function draw(name) {
  const [id, variant] = name.split('@');
  const item = spec.pictures[id];
  if (!item) throw new Error(`unknown picture ${id}`);
  const model = variant ?? spec.model;
  const size = item.size ?? spec.size;
  const prompt = item.from ? item.prompt : `${item.prompt}\n\n${spec[item.style ?? 'style']}`;
  const started = Date.now();
  let response;
  if (item.from) {
    const form = new FormData();
    for (const [k, v] of Object.entries({ model, size, prompt, quality: 'high' })) form.set(k, v);
    if (item.background) form.set('background', item.background);
    const source = await readFile(join(args.ref ?? args.out, `${item.from}.png`));
    form.set('image', new Blob([source], { type: 'image/png' }), 'source.png');
    response = await fetch(API + 'edits', { method: 'POST', headers: { Authorization: `Bearer ${key}` }, body: form });
  } else {
    response = await fetch(API + 'generations', {
      method: 'POST',
      headers: { Authorization: `Bearer ${key}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ model, size, prompt, quality: 'high', n: 1, ...(item.background && { background: item.background }) }),
    });
  }
  const text = await response.text();
  if (!response.ok) throw new Error(`${name}: HTTP ${response.status} ${text.slice(0, 300)}`);
  const data = JSON.parse(text).data[0];
  const bytes = data.b64_json ? Buffer.from(data.b64_json, 'base64') : Buffer.from(await (await fetch(data.url)).arrayBuffer());
  if (bytes.readUInt32BE(0) !== 0x89504e47) throw new Error(`${name}: not a PNG`);
  await writeFile(join(args.out, `${name.replace('@', '-')}.png`), bytes);
  console.log(`${name}: ${bytes.readUInt32BE(16)}x${bytes.readUInt32BE(20)}, ${Math.round((Date.now() - started) / 1000)} s`);
}

const results = await Promise.allSettled(args.only.split(',').map(draw));
for (const r of results) if (r.status === 'rejected') { console.error(String(r.reason.message ?? r.reason)); process.exitCode = 1; }
