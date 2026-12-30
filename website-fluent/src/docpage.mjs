// Renders the four bilingual documentation pages and the bilingual 404 page.
import { REPO, VERSION, esc, svg, renderHead, renderHeader, renderFooter } from './layout.mjs';
import { DOC_SLUGS, DOCS } from './docs.mjs';
import { docSchema } from './schema.mjs';

// Minimal safe formatter: escapes HTML first, then turns `inline code` into <code>.
const fmt = (s) => esc(s).replace(/`([^`]+)`/g, '<code>$1</code>');

function renderCell(cell) {
  if (cell && typeof cell === 'object') {
    if (cell.link) {
      return `<a class="doc-link" href="${esc(cell.href)}" target="_blank" rel="noopener">${esc(cell.link)}</a>`;
    }
    if (cell.badge) {
      return `<span class="doc-badge ${esc(cell.tone || 'muted')}">${esc(cell.badge)}</span>`;
    }
  }
  return fmt(cell);
}

function renderListItem(item) {
  if (item.title) {
    return `<li><b>${fmt(item.title)}</b><span>${fmt(item.text)}</span></li>`;
  }
  return `<li class="plain"><span>${fmt(item.text)}</span></li>`;
}

function renderLinks(links) {
  if (!links?.length) return '';
  return `<div class="doc-links">${links.map((l) => `<a class="doc-link" href="${esc(l.href)}" target="_blank" rel="noopener">${esc(l.label)}${svg('external', 13)}</a>`).join('')}</div>`;
}

function renderSection(sec) {
  if (sec.type === 'release') {
    return `<article class="card doc-card doc-release">
  <header class="doc-release-head">
    <h2 class="doc-release-title">
      <span class="doc-version${sec.latest ? ' latest' : ''}">${esc(sec.version)}</span>
      <time datetime="${esc(sec.date)}">${esc(sec.date)}</time>
    </h2>
    ${sec.releaseUrl ? `<a class="doc-link" href="${esc(sec.releaseUrl)}" target="_blank" rel="noopener">${esc(sec.releaseLabel)}${svg('external', 13)}</a>` : ''}
  </header>
  ${sec.groups.map((g) => `<div class="doc-group">
    ${g.heading ? `<h3>${esc(g.heading)}</h3>` : ''}
    <ul class="doc-list">${g.items.map(renderListItem).join('')}</ul>
  </div>`).join('\n  ')}
</article>`;
  }

  if (sec.type === 'table') {
    return `<section class="card doc-card">
  <h2>${esc(sec.heading)}</h2>
  ${sec.intro ? `<p class="doc-intro">${fmt(sec.intro)}</p>` : ''}
  <div class="table-wrap">
    <table class="doc-table">
      <thead><tr>${sec.columns.map((c) => `<th scope="col">${esc(c)}</th>`).join('')}</tr></thead>
      <tbody>${sec.rows.map((r) => `<tr>${r.map((cell) => `<td>${renderCell(cell)}</td>`).join('')}</tr>`).join('')}</tbody>
    </table>
  </div>
  ${sec.note ? `<p class="doc-note">${fmt(sec.note)}</p>` : ''}
</section>`;
  }

  if (sec.type === 'licenses') {
    return `<section class="card doc-card">
  <h2>${esc(sec.heading)}</h2>
  <div class="doc-licenses">
    ${sec.items.map((item) => item.text
      ? `<details class="doc-license"><summary>${esc(item.title)}${svg('chevron', 14)}</summary><pre>${esc(item.text)}</pre></details>`
      : `<div class="doc-license-note"><h3>${esc(item.title)}</h3><p>${fmt(item.note)}</p>${item.link ? `<a class="doc-link" href="${esc(item.link.href)}" target="_blank" rel="noopener">${esc(item.link.label)}${svg('external', 13)}</a>` : ''}</div>`).join('\n    ')}
  </div>
</section>`;
  }

  const tag = sec.ordered ? 'ol' : 'ul';
  return `<section class="card doc-card">
  <h2>${esc(sec.heading)}</h2>
  ${sec.intro ? `<p class="doc-intro">${fmt(sec.intro)}</p>` : ''}
  ${sec.body ? `<p class="doc-body">${fmt(sec.body)}</p>` : ''}
  ${sec.items ? `<${tag} class="doc-list${sec.ordered ? ' ordered' : ''}">${sec.items.map(renderListItem).join('')}</${tag}>` : ''}
  ${sec.note ? `<p class="doc-note">${fmt(sec.note)}</p>` : ''}
  ${renderLinks(sec.links)}
</section>`;
}

export function docPage(t, slug, { root, siteUrl, path, homeHref, docBase, otherHref }) {
  const doc = DOCS[t.key][slug];
  const assets = `${root}assets`;
  const zhPath = `/${slug}/`;
  const enPath = `/en/${slug}/`;
  const sourceUrl = `${REPO}/blob/main/${doc.sourceFile}`;

  const tabs = DOC_SLUGS.map((s) => {
    const label = t.docs.tabs[s];
    const cur = s === slug ? ' aria-current="page"' : '';
    return `<a href="${esc(`${docBase}${s}/`)}"${cur}>${esc(label)}</a>`;
  }).join('');

  return `<!doctype html>
<html lang="${t.lang}">
${renderHead({
  lang: t.lang,
  key: t.key,
  title: doc.pageTitle,
  description: doc.description,
  root,
  assets,
  siteUrl,
  path,
  zhPath,
  enPath,
  jsonLd: docSchema({ t, siteUrl, path, doc }),
})}
<body>
<a class="skip" href="#main">${esc(t.skip)}</a>
${renderHeader({ t, assets, homeHref, otherHref, isHome: false, findHref: `${homeHref}#things` })}

<main id="main" class="shell doc-wrap">
  <nav class="doc-crumb" aria-label="${esc(t.docs.breadcrumb)}">
    <a href="${esc(homeHref)}">${esc(t.docs.home)}</a>
    <span aria-hidden="true">/</span>
    <span aria-current="page">${esc(doc.title)}</span>
  </nav>

  <header class="doc-header">
    <p class="label">${esc(doc.label)}</p>
    <h1>${esc(doc.title)}</h1>
    <p class="doc-lead">${esc(doc.lead)}</p>
    <div class="doc-meta">
      <span>${esc(doc.updated)}</span>
      <a class="doc-link" href="${esc(sourceUrl)}" target="_blank" rel="noopener">${esc(t.docs.viewSource)} <code>${esc(doc.sourceFile)}</code>${svg('external', 13)}</a>
    </div>
  </header>

  <nav class="doc-tabs" aria-label="${esc(t.docs.sectionsLabel)}">${tabs}</nav>

  ${doc.callout ? `<aside class="card doc-callout">
    <div class="doc-callout-icon" aria-hidden="true">${svg('shield', 18)}</div>
    <div>
      <strong>${esc(doc.callout.title)}</strong>
      <p>${fmt(doc.callout.text)}</p>
      ${doc.callout.link ? `<a class="doc-link" href="${esc(doc.callout.link.href)}" target="_blank" rel="noopener">${esc(doc.callout.link.label)}${svg('external', 13)}</a>` : ''}
      ${renderLinks(doc.callout.links)}
    </div>
  </aside>` : ''}

  <div class="doc-stack">
    ${doc.sections.map(renderSection).join('\n    ')}
  </div>

  <div class="doc-foot-cta">
    <a class="btn subtle" href="${esc(homeHref)}">${svg('arrowLeft', 15)}${esc(t.docs.backHome)}</a>
    <a class="btn accent" href="${esc(`${homeHref}#get`)}">${esc(t.docs.download.replace('{v}', VERSION))}</a>
  </div>
</main>

${renderFooter({ t, assets, homeHref, isHome: false, docBase, featBase: `${docBase}features/`, activeSlug: slug })}
<script src="${assets}/site.js" defer></script>
</body>
</html>
`;
}

export function notFoundPage({ zh, siteUrl }) {
  // Root-absolute paths so 404 renders properly at any unknown path depth.
  return `<!doctype html>
<html lang="zh-CN">
${renderHead({
  lang: 'zh-CN',
  key: 'zh',
  title: '页面未找到 / Page not found — OpenPCManager',
  description: 'OpenPCManager — 开放电脑管家',
  root: '/',
  assets: '/assets',
  siteUrl,
  path: '',
  noindex: true,
})}
<body>
<a class="skip" href="#main">跳到正文</a>
${renderHeader({ t: zh, assets: '/assets', homeHref: '/', otherHref: '/en/', isHome: false, findHref: '/#things' })}

<main id="main" class="shell not-found">
  <div class="card not-found-card">
    <img src="/assets/icon-192.png" alt="OpenPCManager" width="72" height="72">
    <p class="label">404</p>
    <h1>页面没有找到</h1>
    <p class="doc-lead">Page not found. 你访问的地址不存在，或已经移动到新的位置。</p>
    <div class="actions">
      <a class="btn accent" href="/">返回中文首页</a>
      <a class="btn subtle" href="/en/">English Home</a>
    </div>
  </div>
</main>

${renderFooter({ t: zh, assets: '/assets', homeHref: '/', isHome: false, docBase: '/', featBase: '/features/' })}
<script src="/assets/site.js" defer></script>
</body>
</html>
`;
}
