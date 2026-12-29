// Generates the site's pictures with an OpenAI-compatible image API.
//   node website-fluent/tools/generate.mjs --env <file with hudim_key=...> --out <dir>
// The key is only ever sent to the API host below and is never printed.
// Pictures already in --out are skipped, so a failed run can simply be repeated.
import { readFile, writeFile, mkdir, access } from 'node:fs/promises';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const API = 'https://api.hud.im/v1/images/generations';
const args = {};
for (let i = 2; i < process.argv.length; i += 2) args[process.argv[i].replace(/^--/, '')] = process.argv[i + 1];
if (!args.env || !args.out) throw new Error('--env and --out are required');

const key = (await readFile(args.env, 'utf8')).match(/^\s*hudim_key\s*=\s*["']?([^"'\r\n]+)/m)?.[1].trim();
if (!key) throw new Error('hudim_key not found');

const spec = JSON.parse(await readFile(join(dirname(fileURLToPath(import.meta.url)), 'art.json'), 'utf8'));
await mkdir(args.out, { recursive: true });
// Retries rotate through the model family, which reaches different upstream accounts.
const family = [spec.model, `${spec.model}-flare`, `${spec.model}-sunburst`];

async function draw(name) {
  const item = spec.pictures[name];
  const target = join(args.out, `${name}.png`);
  if (await access(target).then(() => true, () => false)) return console.log(`${name}: kept`);
  const prompt = `Generate the image described below right now. Output the picture itself, not a text reply.\n\n${item.prompt}${item.style ? `\n\n${spec[item.style]}` : ''}`;
  for (let attempt = 1; ; attempt++) {
    const started = Date.now();
    try {
      const response = await fetch(API, {
        method: 'POST',
        headers: { Authorization: `Bearer ${key}`, 'Content-Type': 'application/json' },
        body: JSON.stringify({ model: family[(attempt - 1) % family.length], size: item.size, prompt, quality: 'high', n: 1, ...(item.transparent && { background: 'transparent' }) }),
        signal: AbortSignal.timeout(8 * 60_000),
      });
      const text = await response.text();
      if (!response.ok) throw new Error(`HTTP ${response.status} ${text.slice(0, 120)}`);
      const data = JSON.parse(text).data[0];
      const bytes = data.b64_json ? Buffer.from(data.b64_json, 'base64') : Buffer.from(await (await fetch(data.url)).arrayBuffer());
      if (bytes.length < 24 || bytes.readUInt32BE(0) !== 0x89504e47) throw new Error('not a PNG');
      await writeFile(target, bytes);
      return console.log(`${name}: ${bytes.readUInt32BE(16)}x${bytes.readUInt32BE(20)}, ${Math.round((Date.now() - started) / 1000)} s`);
    } catch (e) {
      console.error(`${name} attempt ${attempt}: ${String(e.message ?? e).slice(0, 140)}`);
      if (attempt === 16) throw e;
      await new Promise((r) => setTimeout(r, Math.min(60_000, 8000 * attempt)));
    }
  }
}

const results = await Promise.allSettled(Object.keys(spec.pictures).map(draw));
if (results.some((r) => r.status === 'rejected')) process.exitCode = 1;
