// Generates the website concept pictures with an OpenAI-compatible image API.
//   node design/website/generate.mjs --env <file with hudim_key=...> --out <dir> [--only a,b] [--ref <dir>]
// The key is only ever sent to the API host below and is never printed.
// Pictures that already exist in --out are skipped, so a failed run can simply be repeated.
// Entries with "from" edit an earlier picture and wait for it.
import { readFile, writeFile, mkdir, access } from 'node:fs/promises';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const API = 'https://api.hud.im/v1/images/';
const args = {};
for (let i = 2; i < process.argv.length; i += 2) args[process.argv[i].replace(/^--/, '')] = process.argv[i + 1];
if (!args.env || !args.out) throw new Error('--env and --out are required');

const key = (await readFile(args.env, 'utf8')).match(/^\s*hudim_key\s*=\s*["']?([^"'\r\n]+)/m)?.[1].trim();
if (!key) throw new Error('hudim_key not found');

const spec = JSON.parse(await readFile(join(dirname(fileURLToPath(import.meta.url)), 'prompts.json'), 'utf8'));
await mkdir(args.out, { recursive: true });
const exists = (p) => access(p).then(() => true, () => false);

async function request(name, item) {
  const prompt = item.from || !item.style ? item.prompt : `${item.prompt}\n\n${spec.styles[item.style]}`;
  const model = item.model ?? spec.model;
  const signal = AbortSignal.timeout(9 * 60_000);
  let response;
  if (item.from) {
    const local = join(args.out, `${item.from}.png`);
    const source = await readFile((await exists(local)) ? local : join(args.ref, `${item.from}.png`));
    const form = new FormData();
    for (const [k, v] of Object.entries({ model, size: item.size, prompt, quality: 'high' })) form.set(k, v);
    form.set('image', new Blob([source], { type: 'image/png' }), 'source.png');
    response = await fetch(API + 'edits', { method: 'POST', headers: { Authorization: `Bearer ${key}` }, body: form, signal });
  } else {
    response = await fetch(API + 'generations', {
      method: 'POST',
      headers: { Authorization: `Bearer ${key}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ model, size: item.size, prompt, quality: 'high', n: 1, ...(item.background && { background: item.background }) }),
      signal,
    });
  }
  const text = await response.text();
  if (!response.ok) throw new Error(`HTTP ${response.status} ${text.slice(0, 300)}`);
  const data = JSON.parse(text).data[0];
  const bytes = data.b64_json ? Buffer.from(data.b64_json, 'base64') : Buffer.from(await (await fetch(data.url)).arrayBuffer());
  if (bytes.length < 24 || bytes.readUInt32BE(0) !== 0x89504e47) throw new Error(`${name}: not a PNG`);
  return bytes;
}

async function draw(name) {
  const item = spec.pictures[name];
  if (!item) throw new Error(`unknown picture ${name}`);
  const target = join(args.out, `${name}.png`);
  if (await exists(target)) return console.log(`${name}: kept`);
  for (let attempt = 1; ; attempt++) {
    const started = Date.now();
    try {
      const bytes = await request(name, item);
      await writeFile(target, bytes);
      return console.log(`${name}: ${bytes.readUInt32BE(16)}x${bytes.readUInt32BE(20)}, ${Math.round((Date.now() - started) / 1000)} s`);
    } catch (e) {
      console.error(`${name} attempt ${attempt}: ${e.message ?? e}`);
      if (attempt === 3) throw e;
      await new Promise((r) => setTimeout(r, 8000 * attempt));
    }
  }
}

const names = args.only ? args.only.split(',') : Object.keys(spec.pictures);
const made = new Map();
let running = 0;
const queue = [];
const limit = async (job) => {
  if (running >= 5) await new Promise((r) => queue.push(r));
  else running++;
  try { return await job(); } finally { const next = queue.shift(); if (next) next(); else running--; }
};
function schedule(name) {
  if (!made.has(name)) {
    const from = spec.pictures[name]?.from;
    const first = from && names.includes(from) ? schedule(from) : Promise.resolve();
    made.set(name, first.then(() => limit(() => draw(name))));
  }
  return made.get(name);
}
const results = await Promise.allSettled(names.map(schedule));
const failed = names.filter((_, i) => results[i].status === 'rejected');
if (failed.length) { console.error(`failed: ${failed.join(',')}`); process.exitCode = 1; }
