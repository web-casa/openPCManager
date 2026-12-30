// Central registry for all 16 dedicated feature landing pages + homepage mappings.
import { CORE_FEATURES } from './core.mjs';
import { SYSTEM_FEATURES } from './system.mjs';

export const FEATURES = [...CORE_FEATURES, ...SYSTEM_FEATURES];
export const FEATURE_MAP = new Map(FEATURES.map((f) => [f.slug, f]));
export const FEATURE_SLUGS = FEATURES.map((f) => f.slug);

export const FEATURE_GROUPS = ['clean', 'protect', 'system', 'craft'];

// Every Hero node (10), Bento card (12), and Problem card (8) maps cleanly to a dedicated landing page.
export const HERO_TO_FEATURE = {
  startup: 'startup',
  uninstall: 'apps',
  systemclean: 'cleanup',
  duplicates: 'duplicates',
  web: 'network',
  hardware: 'hardware',
  popups: 'popups',
  history: 'recovery',
  services: 'services',
  contextmenu: 'contextmenu',
};

export const BENTO_TO_FEATURE = {
  plan: 'cleanup',
  space: 'space',
  boot: 'startup',
  defender: 'security',
  recovery: 'recovery',
  update: 'apps',
  wizard: 'diagnostics',
  dev: 'developer',
  cli: 'cli-mcp',
  themes: 'themes',
  network: 'network',
  hardware: 'hardware',
};

export const FIX_TO_FEATURE = [
  'startup',     // 开机很慢 / Slow to start
  'space',       // C 盘满了 / C: is full
  'network',     // 连不上网 / No network
  'diagnostics', // 软件打不开 / An app will not open
  'diagnostics', // 文件删不掉 / A file will not delete
  'diagnostics', // 突然很卡 / Suddenly sluggish
  'hardware',    // 掉电很快 / Battery drains
  'diagnostics', // 说不准 / Not sure
];

// Build-time integrity check: ensure zh/en parity and valid related/mapping slugs.
const shape = (v, at = '') =>
  (v && typeof v === 'object' ? Object.keys(v).sort().flatMap((k) => shape(v[k], `${at}.${k}`)) : [at]);

for (const f of FEATURES) {
  if (!FEATURE_GROUPS.includes(f.group)) throw new Error(`Invalid group "${f.group}" on feature ${f.slug}`);
  const [zhShape, enShape] = [shape(f.zh), shape(f.en)];
  const diff = [...zhShape.filter((k) => !enShape.includes(k)), ...enShape.filter((k) => !zhShape.includes(k))];
  if (diff.length) throw new Error(`Feature ${f.slug} zh/en shape mismatch: ${diff.join(', ')}`);
  for (const rel of f.related) {
    if (!FEATURE_MAP.has(rel)) throw new Error(`Feature ${f.slug} references unknown related slug "${rel}"`);
  }
}
for (const [k, s] of [...Object.entries(HERO_TO_FEATURE), ...Object.entries(BENTO_TO_FEATURE)]) {
  if (!FEATURE_MAP.has(s)) throw new Error(`Mapping "${k}" points to unknown feature "${s}"`);
}
for (const s of FIX_TO_FEATURE) {
  if (!FEATURE_MAP.has(s)) throw new Error(`FIX_TO_FEATURE points to unknown feature "${s}"`);
}
