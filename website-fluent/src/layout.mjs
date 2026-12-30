// Shared HTML shell helpers for the homepage, documentation subpages, and 404 page.
export const REPO = 'https://github.com/web-casa/openPCManager';
export const SITE = 'https://openpcmanager.com';
export const STORE = 'https://apps.microsoft.com/detail/9N115CJ0V05T';
export const VERSION = '0.6.0';
export const TESTS = '1,186'; // CHANGELOG 0.6.0

export const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

export const ICON = {
  search: '<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/>',
  moon: '<path d="M20 14.5A8 8 0 0 1 9.500 4a8 8 0 1 0 10.500 10.500Z"/>',
  sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M2 12h2M20 12h2M5 5l1.5 1.5M17.500 17.500 19 19M5 19l1.500-1.500M17.500 6.500 19 5"/>',
  chevron: '<path d="m6 9 6 6 6-6"/>',
  external: '<path d="M7 17 17 7M10 7h7v7"/>',
  arrowLeft: '<path d="M19 12H5m6 6-6-6 6-6"/>',
  shield: '<path d="M12 3l7 3v5c0 4.5-3 8.5-7 10-4-1.5-7-5.5-7-10V6z"/><path d="m9 12 2 2 4-4"/>',
};

export const svg = (name, size = 16, extra = '') =>
  `<svg ${extra} width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICON[name]}</svg>`;

export function renderHead({
  lang,
  key,
  title,
  description,
  root,
  assets,
  siteUrl,
  path,
  zhPath = '/',
  enPath = '/en/',
  noindex = false,
  jsonLd = null,
}) {
  const canonical = siteUrl && path ? `${siteUrl}${path}` : '';
  const siteName = key === 'zh' ? '开放电脑管家 OpenPCManager' : 'OpenPCManager';
  const locale = key === 'zh' ? 'zh_CN' : 'en_US';
  const localeAlt = key === 'zh' ? 'en_US' : 'zh_CN';
  const ogImg = siteUrl ? `${siteUrl}/assets/og-${key}.png` : '';
  const alt = siteUrl && !noindex
    ? `<link rel="canonical" href="${esc(canonical)}">
<meta property="og:site_name" content="${esc(siteName)}">
<meta property="og:locale" content="${locale}">
<meta property="og:locale:alternate" content="${localeAlt}">
<meta property="og:url" content="${esc(canonical)}">
<meta property="og:image" content="${esc(ogImg)}">
<meta property="og:image:width" content="1200">
<meta property="og:image:height" content="630">
<meta property="og:image:alt" content="${esc(title)}">
<meta name="twitter:card" content="summary_large_image">
<meta name="twitter:title" content="${esc(title)}">
<meta name="twitter:description" content="${esc(description)}">
<meta name="twitter:image" content="${esc(ogImg)}">
<link rel="alternate" hreflang="zh-CN" href="${esc(siteUrl)}${zhPath}">
<link rel="alternate" hreflang="en" href="${esc(siteUrl)}${enPath}">
<link rel="alternate" hreflang="x-default" href="${esc(siteUrl)}${zhPath}">
<link rel="alternate" type="text/plain" title="LLMs.txt" href="${esc(siteUrl)}/llms.txt">`
    : '';
  const ldTag = jsonLd
    ? `<script type="application/ld+json">${JSON.stringify(jsonLd).replace(/</g, '\\u003c')}</script>\n`
    : '';

  return `<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<title>${esc(title)}</title>
<meta name="description" content="${esc(description)}">
${noindex ? '<meta name="robots" content="noindex">\n' : ''}<meta name="color-scheme" content="light dark">
<meta name="theme-color" content="#f3f3f3" media="(prefers-color-scheme: light)">
<meta name="theme-color" content="#202020" media="(prefers-color-scheme: dark)">
<script>try{var t=localStorage.getItem('theme')}catch(e){}document.documentElement.dataset.theme=t||(matchMedia('(prefers-color-scheme: dark)').matches?'dark':'light');document.documentElement.classList.add('js')</script>
<meta property="og:type" content="website">
<meta property="og:title" content="${esc(title)}">
<meta property="og:description" content="${esc(description)}">
${alt ? `${alt}\n` : ''}<link rel="manifest" href="${root}site.webmanifest">
<link rel="icon" href="${root}favicon.ico" sizes="any">
<link rel="icon" type="image/png" href="${assets}/favicon-32.png" sizes="32x32">
<link rel="icon" type="image/png" href="${assets}/favicon-16.png" sizes="16x16">
<link rel="icon" type="image/png" href="${assets}/icon-192.png" sizes="192x192">
<link rel="apple-touch-icon" href="${assets}/apple-touch-icon.png" sizes="180x180">
<link rel="stylesheet" href="${assets}/site.css">
${ldTag}</head>`;
}

export function renderHeader({ t, assets, homeHref = '#top', otherHref, isHome = true, findHref = '#things' }) {
  const navHref = (id) => (isHome ? `#${id}` : `${homeHref}#${id}`);
  const findControl = isHome
    ? `<button type="button" class="ctl find" data-find>${svg('search', 14)}<span>${esc(t.search)}</span><kbd>Ctrl K</kbd></button>`
    : `<a class="ctl find" href="${esc(findHref)}" data-find-link>${svg('search', 14)}<span>${esc(t.search)}</span><kbd>Ctrl K</kbd></a>`;

  return `<header class="bar">
  <div class="shell">
    <a class="logo" href="${esc(isHome ? '#top' : homeHref)}"><img class="mark" src="${assets}/logo.png" alt="" width="26" height="26"><span>${esc(t.brand[0])}<em>${esc(t.brand[1])}</em></span></a>
    <nav aria-label="${esc(t.brand.join(''))}">${t.nav.map(([id, name]) => `<a href="${esc(navHref(id))}">${esc(name)}</a>`).join('')}<i class="ink" aria-hidden="true"></i></nav>
    <div class="tools">
      ${findControl}
      <a class="ctl lang" href="${esc(otherHref)}" lang="${t.other.lang}" hreflang="${t.other.lang}">${esc(t.other.label)}</a>
      <button type="button" class="ctl icon" id="theme" aria-label="${esc(t.theme)}">${svg('moon', 16, 'class="to-dark"')}${svg('sun', 16, 'class="to-light"')}</button>
    </div>
  </div>
</header>`;
}

export function renderFooter({ t, assets, homeHref = '#top', isHome = true, docBase = '', featBase = 'features/', activeSlug = '' }) {
  const navHref = (id) => (isHome ? `#${id}` : `${homeHref}#${id}`);
  const exploreLinks = [
    ...t.nav.map(([id, name]) => `<a href="${esc(navHref(id))}">${esc(name)}</a>`),
    `<a href="${esc(featBase)}"${activeSlug === 'features' ? ' aria-current="page"' : ''}>${esc(t.foot.allFeatures)}</a>`,
  ].join('');
  const projectLinks = [
    `<a href="${REPO}" target="_blank" rel="noopener">${esc(t.foot.source)}</a>`,
    ...t.foot.docLinks.map(([slug, name]) => {
      const cur = activeSlug === slug ? ' aria-current="page"' : '';
      return `<a href="${esc(`${docBase}${slug}/`)}"${cur}>${esc(name)}</a>`;
    }),
  ].join('');

  return `<footer>
  <div class="shell cols">
    <div><p class="brand"><img class="brand-mark" src="${assets}/logo.png" alt="" width="20" height="20"><span>${esc(t.brand[0])}<em>${esc(t.brand[1])}</em></span></p><p>${esc(t.foot.tagline)}</p></div>
    <nav aria-label="${esc(t.foot.explore)}"><p>${esc(t.foot.explore)}</p>${exploreLinks}</nav>
    <nav aria-label="${esc(t.foot.project)}"><p>${esc(t.foot.project)}</p>${projectLinks}</nav>
  </div>
  <div class="shell fine"><p>${esc(t.foot.note)}</p><p><a href="https://web.casa" target="_blank" rel="noopener">${esc(t.foot.by)}</a></p></div>
  <div class="wordmark" aria-hidden="true"><span data-glow>OpenPCManager</span></div>
</footer>`;
}
