// The one page, rendered once per language by build.mjs.
const REPO = 'https://github.com/web-casa/openPCManager';
const RELEASES = `${REPO}/releases`;

const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

// Demo rows: key, size in MB, ticked by default, how it comes back.
const DEMO = [
  ['chrome', 972, true, 'regen'],
  ['edge', 840, true, 'regen'],
  ['temp', 532, true, 'regen'],
  ['shader', 112, true, 'regen'],
  ['thumbs', 96, true, 'regen'],
  ['npm', 792, false, 'download'],
  ['dumps', 360, false, 'quarantine'],
];

const TILES = [
  ['clean', 'broom'], ['shield', 'shield'], ['rocket', 'rocket'], ['box', 'box'],
  ['folder', 'folder'], ['popup', 'popup'], ['lens', 'lens'], ['toolbox', 'toolbox'],
];

export default function page(t, { root, released, siteUrl, path }) {
  const a = `${root}assets`;
  const shot = (name, theme) => `${a}/shots/${t.shotLang}-${name}-${theme}.webp`;
  const url = siteUrl ? siteUrl + path : '';
  const jsText = { ask: t.ask, get: t.get, faces: t.faces };
  const jsonLd = {
    '@context': 'https://schema.org', '@type': 'SoftwareApplication', name: 'OpenPCManager', alternateName: '开放电脑管家',
    operatingSystem: 'Windows 11', applicationCategory: 'UtilitiesApplication', license: 'https://www.gnu.org/licenses/gpl-3.0.html',
    offers: { '@type': 'Offer', price: 0, priceCurrency: 'USD' }, description: t.description,
  };
  const art = (name, extra = '') => `<img src="${a}/img/clay-${name}.webp" alt="" width="560" height="560" loading="lazy" decoding="async"${extra}>`;

  return `<!doctype html>
<html lang="${t.lang}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<title>${esc(t.title)}</title>
<meta name="description" content="${esc(t.description)}">
<meta name="theme-color" content="#fff6ea">
<meta name="color-scheme" content="light">
<meta property="og:type" content="website">
<meta property="og:title" content="${esc(t.title)}">
<meta property="og:description" content="${esc(t.description)}">
${siteUrl ? `<link rel="canonical" href="${url}">
<meta property="og:url" content="${url}">
<meta property="og:image" content="${siteUrl}/assets/og-${t.lang}.png">
<meta name="twitter:card" content="summary_large_image">
<link rel="alternate" hreflang="zh-CN" href="${siteUrl}/">
<link rel="alternate" hreflang="en" href="${siteUrl}/en/">` : ''}
<link rel="icon" href="${a}/favicon-32.png" sizes="32x32">
<link rel="icon" href="${a}/icon-192.png" sizes="192x192">
<link rel="apple-touch-icon" href="${a}/apple-touch-icon.png">
<link rel="stylesheet" href="${a}/fonts/fonts.css">
<link rel="stylesheet" href="${a}/site.css">
<link rel="preload" as="image" href="${a}/img/clay-desk.webp" imagesrcset="${a}/img/clay-desk-768.webp 768w, ${a}/img/clay-desk.webp 1536w" imagesizes="(max-width: 980px) 100vw, 980px">
<script type="application/ld+json">${JSON.stringify(jsonLd)}</script>
</head>
<body>
<a class="skip" href="#main">${esc(t.skip)}</a>
<header class="bar">
  <a class="logo" href="#top"><img src="${a}/icon-192.png" alt="" width="32" height="32">${esc(t.brand)}</a>
  <nav aria-label="${esc(t.brand)}">${Object.entries(t.nav).map(([id, label]) => `<a href="#${id}">${esc(label)}</a>`).join('')}</nav>
  <a class="lang" href="${t.other.href}" lang="${t.other.lang}" hreflang="${t.other.lang}">${esc(t.other.label)}</a>
  <a class="btn small" href="#get">${esc(t.download)}</a>
  <i class="meter" aria-hidden="true"></i>
</header>

<main id="main">
<div class="hero wrap" id="top">
  <p class="badge">${esc(t.hero.badge)}</p>
  <h1>${esc(t.hero.line1)}<br><em>${esc(t.hero.line2)}<svg viewBox="0 0 300 20" preserveAspectRatio="none" aria-hidden="true"><path d="M4 14 C 80 2, 180 2, 296 12"/></svg></em>${esc(t.hero.end)}</h1>
  <p class="lede">${esc(t.hero.lede)}</p>
  <div class="actions"><a class="btn" href="#get">${esc(t.download)}</a><a class="btn alt" href="#ask">${esc(t.hero.try)}</a></div>
  <div class="stage">
    <img class="desk" src="${a}/img/clay-desk.webp" srcset="${a}/img/clay-desk-768.webp 768w, ${a}/img/clay-desk.webp 1536w" sizes="(max-width: 980px) 100vw, 980px" width="1536" height="1024" alt="${esc(t.hero.deskAlt)}" fetchpriority="high">
    ${['broom', 'shield', 'lens', 'rocket'].map((name, i) => `<button type="button" class="toy" data-say="${esc(t.hero.toys[i][1])}" aria-label="${esc(`${t.hero.toys[i][0]} · ${t.hero.drag}`)}"><img src="${a}/img/clay-${name}.webp" alt="" width="560" height="560" draggable="false"></button>`).join('\n    ')}
  </div>
  <p class="hint" id="hint" aria-live="polite">${esc(t.hero.hint)}</p>
</div>

<ul class="chips wrap">${t.chips.map((c) => `<li data-reveal>${esc(c)}</li>`).join('')}</ul>

<section class="wrap mid" id="can">
  <h2 data-reveal>${esc(t.can.title)}</h2>
  <p class="sub" data-reveal>${esc(t.can.sub)}</p>
  <div class="bento">
    ${TILES.map(([key, img]) => `<article class="tile t-${key}" data-reveal><div><h3>${esc(t.can.tiles[key][0])}</h3><p>${esc(t.can.tiles[key][1])}</p></div>${art(img)}</article>`).join('\n    ')}
  </div>
</section>

<section class="wrap" id="ask">
  <div class="try">
  <div class="try-head">
    <h2 data-reveal>${esc(t.ask.title1)}<br>${esc(t.ask.title2)}</h2>
    <ol class="steps">${t.ask.steps.map((s, i) => `<li${i ? '' : ' class="on" aria-current="step"'}><b>${i + 1}</b>${esc(s)}</li>`).join('')}</ol>
  </div>
  <div class="board" data-reveal data-state="idle">
    <h3 id="board-title" aria-live="polite">${esc(t.ask.idle)}</h3>
    <ul class="rows">
      ${DEMO.map(([key, mb, on, how]) => {
        const [name, why, never] = t.ask.items[key];
        return `<li class="row">
        <label><input type="checkbox" data-mb="${mb}"${on ? ' checked' : ''} disabled><span>${esc(name)}${on ? '' : `<small>${esc(t.ask.needs)}</small>`}</span><b>${mb} MB</b></label>
        <button type="button" class="why" aria-expanded="false" aria-controls="why-${key}" disabled>${esc(t.ask.why)}</button>
        <dl id="why-${key}" hidden><dt>${esc(t.ask.whyLabel)}</dt><dd>${esc(why)}</dd><dt>${esc(t.ask.recoveryLabel)}</dt><dd>${esc(t.ask.recovery[how])}</dd><dt>${esc(t.ask.neverLabel)}</dt><dd>${esc(never)}</dd></dl>
      </li>`;
      }).join('\n      ')}
    </ul>
    <button type="button" class="btn" id="go">${esc(t.ask.scan)}</button>
    <p class="hint">${esc(t.ask.note)}</p>
  </div>
  </div>
  <figure class="proof" data-reveal>
    <img src="${shot('simple-clean', 'light')}" alt="${esc(t.ask.shotAlt)}" width="1280" height="820" loading="lazy" decoding="async">
    <figcaption>${esc(t.ask.shotCaption)}</figcaption>
  </figure>
</section>

<section class="wrap mid" id="undo">
  <div class="art-title" data-reveal>${art('undo')}<h2>${esc(t.undo.title)}</h2></div>
  <p class="sub" data-reveal>${esc(t.undo.sub)}</p>
  <ul class="cards">${t.undo.cards.map(([big, name, text]) => `<li data-reveal><b>${esc(big)}</b><h3>${esc(name)}</h3><p>${esc(text)}</p></li>`).join('')}</ul>
</section>

<section class="wrap mid" id="never">
  <div class="art-title" data-reveal>${art('globe')}<h2>${esc(t.never.title)}</h2></div>
  <ul class="nots">${t.never.items.map(([what, why]) => `<li data-reveal><s>${esc(what)}</s><p>${esc(why)}</p></li>`).join('')}</ul>
</section>

<section class="wrap mid" id="faces">
  <h2 data-reveal>${esc(t.faces.title)}</h2>
  <p class="sub" data-reveal>${esc(t.faces.sub)}</p>
  <div class="seg" role="group" aria-label="${esc(t.faces.theme)}" data-group="theme">
    <button type="button" data-value="light" aria-pressed="true">${esc(t.faces.light)}</button>
    <button type="button" data-value="dark" aria-pressed="false">${esc(t.faces.dark)}</button>
  </div>
  <div class="compare" id="compare" data-reveal>
    <img data-shot="simple-home" src="${shot('simple-home', 'light')}" alt="${esc(t.faces.simpleAlt)}" width="1280" height="820" loading="lazy">
    <img class="over" data-shot="classic-home" src="${shot('classic-home', 'light')}" alt="${esc(t.faces.classicAlt)}" width="1280" height="820" loading="lazy">
    <span class="handle" aria-hidden="true"></span>
    <input type="range" min="0" max="100" value="50" aria-label="${esc(t.faces.slider)}">
  </div>
  <div class="who"><span>← ${esc(t.faces.simple)}</span><small>${esc(t.faces.note)}</small><span>${esc(t.faces.classic)} →</span></div>
</section>

<section class="wrap">
  <div class="geek" data-reveal>
    <div>
      <p class="badge">${esc(t.geek.badge)}</p>
      <h2>${esc(t.geek.title)}</h2>
      <p>${esc(t.geek.body)}</p>
      <a class="btn alt" href="${REPO}">${esc(t.geek.link)} ↗</a>
    </div>
    <pre aria-hidden="true"><b>$</b> pcctl scan
<b>$</b> pcctl plan --scan-id … --free-gb 20
<b>$</b> pcctl mcp
<i>✕ approve</i>
<i>✕ delete</i></pre>
  </div>
</section>

<section class="wrap faq" id="faq">
  <h2 class="mid" data-reveal>${esc(t.faq.title)}</h2>
  ${t.faq.items.map(([q, answer]) => `<details data-reveal><summary>${esc(q)}</summary><p>${esc(answer)}</p></details>`).join('\n  ')}
</section>

<section class="wrap" id="get">
  <div class="get" data-reveal>
    <img class="house" src="${a}/img/clay-house.webp" alt="" width="900" height="600" loading="lazy">
    <h2>${esc(t.get.title)}</h2>
    <p class="sub" id="get-sub">${esc(t.get.sub)}</p>
    <p class="away" id="away" hidden>${esc(t.get.notWindows)} <button type="button" id="copy">${esc(t.get.copy)}</button></p>
    <div class="seg" role="group" aria-label="${esc(t.get.edition)}" data-group="edition">
      <button type="button" data-value="setup" aria-pressed="true">${esc(t.get.setup)}</button>
      <button type="button" data-value="portable" aria-pressed="false">${esc(t.get.portable)}</button>
    </div>
    <p class="note" id="edition-note" aria-live="polite">${esc(t.get.setupNote)}</p>
    <div class="actions">
      ${['x64', 'arm64'].map((arch) => `<a class="pick" data-arch="${arch}" href="${RELEASES}"><em hidden>${esc(t.get.recommended)}</em><b>${esc(t.get.button.replace('{arch}', arch === 'x64' ? 'x64' : 'ARM64'))}</b><span>${esc(t.get[arch])}</span></a>`).join('\n      ')}
    </div>
    <small>${esc(t.get.how)}<br>${esc(t.get.needs)}${released ? '' : `<br>${esc(t.get.unreleased)}`}</small>
  </div>
</section>
</main>

<footer class="wrap">
  <p>${esc(t.brand)}${t.brandSub ? ` · ${esc(t.brandSub)}` : ''}</p>
  <nav aria-label="${esc(t.footer.source)}"><a href="${REPO}">${esc(t.footer.source)}</a><a href="${REPO}/blob/main/LICENSE">${esc(t.footer.license)}</a><a href="${REPO}/blob/main/THIRD-PARTY-NOTICES.md">${esc(t.footer.notices)}</a></nav>
  <p>${esc(t.footer.about)}<br>${esc(t.footer.art)}</p>
</footer>

<script type="application/json" id="i18n">${JSON.stringify(jsText).replace(/</g, '\\u003c')}</script>
<script src="${a}/site.js" defer></script>
</body>
</html>
`;
}
