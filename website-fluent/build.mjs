// Builds the static site into website-fluent/public.
//   node website-fluent/build.mjs
//   SITE_URL=https://openpcmanager.com node website-fluent/build.mjs
import { writeFile, mkdir, copyFile } from 'node:fs/promises';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import page from './src/page.mjs';
import { docPage, notFoundPage } from './src/docpage.mjs';
import { DOC_SLUGS } from './src/docs.mjs';
import { featuresIndexPage, featureDetailPage } from './src/featurepage.mjs';
import { FEATURE_SLUGS } from './src/features/index.mjs';
import { buildLlmsTxt, buildLlmsFullTxt } from './src/llms.mjs';
import { load } from './src/data.mjs';
import zh from './src/zh.mjs';
import en from './src/en.mjs';

const LASTMOD = '2026-12-29';
const here = dirname(fileURLToPath(import.meta.url));
const out = join(here, 'public');
const siteUrl = (process.env.SITE_URL ?? '').replace(/\/+$/, '');

const shape = (v, at = '') => (v && typeof v === 'object' ? Object.keys(v).sort().flatMap((k) => shape(v[k], `${at}.${k}`)) : [at]);
const [a, b] = [shape(zh), shape(en)];
const missing = [...a.filter((k) => !b.includes(k)), ...b.filter((k) => !a.includes(k))];
if (missing.length) throw new Error(`zh/en strings differ: ${missing.join(', ')}`);

await mkdir(join(out, 'en'), { recursive: true });
await mkdir(join(out, 'assets'), { recursive: true });
await mkdir(join(out, 'features'), { recursive: true });
await mkdir(join(out, 'en', 'features'), { recursive: true });

let count = 0;

// 1. Homepages (2)
for (const [strings, file, where] of [
  [zh, join(out, 'index.html'), { root: './', path: '/' }],
  [en, join(out, 'en', 'index.html'), { root: '../', path: '/en/' }],
]) {
  await writeFile(file, page(strings, await load(strings.key), { ...where, siteUrl }));
  count++;
}

// 2. Policy & changelog pages (8)
for (const slug of DOC_SLUGS) {
  await mkdir(join(out, slug), { recursive: true });
  await mkdir(join(out, 'en', slug), { recursive: true });

  await writeFile(
    join(out, slug, 'index.html'),
    docPage(zh, slug, {
      root: '../',
      siteUrl,
      path: `/${slug}/`,
      homeHref: '../',
      docBase: '../',
      otherHref: `../en/${slug}/`,
    }),
  );
  count++;

  await writeFile(
    join(out, 'en', slug, 'index.html'),
    docPage(en, slug, {
      root: '../../',
      siteUrl,
      path: `/en/${slug}/`,
      homeHref: '../',
      docBase: '../',
      otherHref: `../../${slug}/`,
    }),
  );
  count++;
}

// 3. Features hub directory (2)
await writeFile(
  join(out, 'features', 'index.html'),
  featuresIndexPage(zh, {
    root: '../',
    siteUrl,
    path: '/features/',
    homeHref: '../',
    docBase: '../',
    featBase: './',
    otherHref: '../en/features/',
  }),
);
count++;

await writeFile(
  join(out, 'en', 'features', 'index.html'),
  featuresIndexPage(en, {
    root: '../../',
    siteUrl,
    path: '/en/features/',
    homeHref: '../',
    docBase: '../',
    featBase: './',
    otherHref: '../../features/',
  }),
);
count++;

// 4. Dedicated feature landing pages (16 x 2 = 32)
for (const slug of FEATURE_SLUGS) {
  await mkdir(join(out, 'features', slug), { recursive: true });
  await mkdir(join(out, 'en', 'features', slug), { recursive: true });

  await writeFile(
    join(out, 'features', slug, 'index.html'),
    featureDetailPage(zh, slug, {
      root: '../../',
      siteUrl,
      path: `/features/${slug}/`,
      homeHref: '../../',
      docBase: '../../',
      featBase: '../',
      otherHref: `../../en/features/${slug}/`,
    }),
  );
  count++;

  await writeFile(
    join(out, 'en', 'features', slug, 'index.html'),
    featureDetailPage(en, slug, {
      root: '../../../',
      siteUrl,
      path: `/en/features/${slug}/`,
      homeHref: '../../',
      docBase: '../../',
      featBase: '../',
      otherHref: `../../../features/${slug}/`,
    }),
  );
  count++;
}

// 5. Bilingual 404 page (1)
await writeFile(join(out, '404.html'), notFoundPage({ zh, siteUrl }));
count++;

for (const name of ['site.css', 'site.js']) {
  await copyFile(join(here, 'src', name), join(out, 'assets', name));
}

// 6. Web manifest (PWA / installable branding metadata)
const manifest = {
  name: '开放电脑管家 OpenPCManager',
  short_name: 'OpenPCManager',
  description: zh.description,
  start_url: '/',
  display: 'browser',
  background_color: '#f3f3f3',
  theme_color: '#005fb8',
  icons: [
    { src: '/assets/icon-192.png', sizes: '192x192', type: 'image/png' },
    { src: '/assets/apple-touch-icon.png', sizes: '180x180', type: 'image/png' },
  ],
};
await writeFile(join(out, 'site.webmanifest'), `${JSON.stringify(manifest, null, 2)}\n`);

// 7. GEO discovery files: llms.txt & llms-full.txt
await writeFile(join(out, 'llms.txt'), buildLlmsTxt(siteUrl));
await writeFile(join(out, 'llms-full.txt'), buildLlmsFullTxt(siteUrl));

// 8. Security, caching & crawler headers
const headers = `/*
  X-Content-Type-Options: nosniff
  Referrer-Policy: strict-origin-when-cross-origin
  X-Frame-Options: DENY
  Permissions-Policy: camera=(), microphone=(), geolocation=()

/404.html
  X-Robots-Tag: noindex

/llms.txt
  Content-Type: text/plain; charset=utf-8
  Cache-Control: public, max-age=3600

/llms-full.txt
  Content-Type: text/plain; charset=utf-8
  Cache-Control: public, max-age=3600

/assets/img/*
  Cache-Control: public, max-age=31536000, immutable

/assets/shots/*
  Cache-Control: public, max-age=31536000, immutable

/assets/features/*
  Cache-Control: public, max-age=31536000, immutable
`;
await writeFile(join(out, '_headers'), headers);

// 9. Explicit robots.txt welcoming traditional search & AI retrieval crawlers
const allowAgents = [
  'Googlebot',
  'Bingbot',
  'Baiduspider',
  'OAI-SearchBot',
  'ChatGPT-User',
  'GPTBot',
  'ClaudeBot',
  'Claude-SearchBot',
  'PerplexityBot',
  'Google-Extended',
  'Applebot-Extended',
  '*',
];
const robots = [
  ...allowAgents.map((ua) => `User-agent: ${ua}\nAllow: /\n`),
  ...(siteUrl ? [`Sitemap: ${siteUrl}/sitemap.xml`, `# LLMs: ${siteUrl}/llms.txt`] : []),
].join('\n') + '\n';
await writeFile(join(out, 'robots.txt'), robots);

// 10. Multilingual XML sitemap with <lastmod> and hreflang alternates
if (siteUrl) {
  const routes = [
    ['/', '/en/'],
    ...DOC_SLUGS.map((slug) => [`/${slug}/`, `/en/${slug}/`]),
    ['/features/', '/en/features/'],
    ...FEATURE_SLUGS.map((slug) => [`/features/${slug}/`, `/en/features/${slug}/`]),
  ];
  const entries = routes.flatMap(([zhPath, enPath]) => [zhPath, enPath].map((p) => `  <url>
    <loc>${siteUrl}${p}</loc>
    <lastmod>${LASTMOD}</lastmod>
    <xhtml:link rel="alternate" hreflang="zh-CN" href="${siteUrl}${zhPath}"/>
    <xhtml:link rel="alternate" hreflang="en" href="${siteUrl}${enPath}"/>
    <xhtml:link rel="alternate" hreflang="x-default" href="${siteUrl}${zhPath}"/>
  </url>`)).join('\n');
  const sitemap = `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9"
        xmlns:xhtml="http://www.w3.org/1999/xhtml">
${entries}
</urlset>
`;
  await writeFile(join(out, 'sitemap.xml'), sitemap);
}

console.log(`built ${count} HTML pages + llms.txt + llms-full.txt + site.webmanifest into ${out}${siteUrl ? ` (SITE_URL=${siteUrl})` : ''}`);
